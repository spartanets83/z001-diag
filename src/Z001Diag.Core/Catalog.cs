using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public sealed class Catalog
{
    private static readonly Assembly Assembly = typeof(Catalog).Assembly;
    private readonly Dictionary<string, Dictionary<string, JsonObject>> tables = [];
    private readonly List<Hazard> hazards = [];
    public IReadOnlyList<Hazard> Hazards => hazards.AsReadOnly();
    private readonly Dictionary<string,string> deferred = [];
    private Dictionary<string,JsonObject> Table(string kind)
    {
        if (deferred.Remove(kind,out string? resource))
            Load(resource[5..], Resource(resource), false);
        return tables[kind];
    }
    public IEnumerable<JsonObject> Rows(string kind) => Table(kind).Values;
    public JsonObject? Find(string kind, string id) => Table(kind).GetValueOrDefault(id);
    public JsonObject Get(string kind, string id) => Table(kind)[id];

    public IReadOnlySet<(ushort Target, ushort Did)> DriveSafe { get; }

    public Catalog(string? additions = null, Action<string>? warning = null)
    {
        var resources = Assembly.GetManifestResourceNames().Where(n => n.StartsWith("data/", StringComparison.Ordinal))
            .OrderBy(n => n != "data/sources.yaml").ThenBy(n => n, StringComparer.Ordinal);
        foreach (var resource in resources)
        {
            var path = resource.Replace('\\','/');
            if (path is "data/dtc/generic.yaml" or "data/dtc/p4-lengths.yaml")
                deferred.Add(Path.GetFileNameWithoutExtension(path),resource);
            else Load(path[5..],Resource(resource),false);
        }
        // Capture only shipped allowlisted pairs before loading any overrides.
        // rc.11, LIVE-07: the 2024 car answers the same identifiers at the declared alternate of a silent module
        // (BECM 0x1635 → BMU 0x1695). Such a pair is allowed only where the signal carries its own formula for that
        // address, and, as for every other pair, only after a successful read while standing still.
        DriveSafe = Rows("signals").Where(r => (bool?)r["drive_safe"] == true)
            .SelectMany(r =>
            {
                string module = (string)r["modules"]![0]!;
                ushort did = Connection.Hex((string)r["did"]!);
                var alternates = Rows("modules").Where(m => (string?)m["address"] == "0x" + module)
                    .Select(m => (string?)m["alternate"]).OfType<string>().Select(a => a[2..])
                    .Where(a => r["overrides"]?[a] != null);
                return alternates.Prepend(module).Select(a => (Connection.Hex(a), did));
            })
            .ToFrozenSet();
        if (additions is null || !Directory.Exists(additions)) return;
        foreach (string file in Directory.GetFiles(additions, "*.yaml", SearchOption.AllDirectories)
                     .OrderBy(p => Path.GetFileName(p) != "sources.yaml").ThenBy(p => p, StringComparer.Ordinal))
        {
            try { Load(Path.GetRelativePath(additions, file).Replace('\\', '/'), File.ReadAllText(file), true); }
            catch (Exception e) when (e is IOException or ArgumentException or FormatException or InvalidDataException
                                          or YamlDotNet.Core.YamlException or JsonException or InvalidOperationException or OverflowException or InvalidCastException or UnauthorizedAccessException)
            { warning?.Invoke($"{file}: {e.Message}"); }
        }
    }

    private static string Resource(string name)
    {
        using var stream = Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // Preserve decimal spelling instead of round-tripping YAML numbers through float.
    private static JsonNode? ReadYaml(IParser parser, int depth = 0)
    {
        if (depth > 48) throw new InvalidDataException("YAML nesting limit.");
        if (parser.TryConsume<SequenceStart>(out _))
        {
            JsonArray list = [];
            while (!parser.TryConsume<SequenceEnd>(out _)) list.Add(ReadYaml(parser, depth + 1));
            return list;
        }
        if (parser.TryConsume<MappingStart>(out _))
        {
            JsonObject fields = [];
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                string key = parser.Consume<Scalar>().Value;
                fields.Add(key, ReadYaml(parser, depth + 1));
            }
            return fields;
        }
        var scalar = parser.Consume<Scalar>();
        string text = scalar.Value;
        if (scalar.Style == ScalarStyle.Plain)
        {
            if (text is "null" or "~" or "") return null;
            if (text is "true" or "false" || decimal.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out _)) return JsonNode.Parse(text);
        }
        return JsonValue.Create(text);
    }

    private void Load(string path, string content, bool addition)
    {
        string[] parts = path.Split('/');
        string kind = parts[0] switch
        {
            "vehicles" or "modules" or "dids" or "signals" or "models" => parts[0],
            "battery" or "dtc" => Path.GetFileNameWithoutExtension(parts[^1]),
            _ => Path.GetFileNameWithoutExtension(parts[0])
        };
        if (addition && kind is "live" or "fields" or "vhal" or "selftests" or "states") throw new InvalidDataException("Built-in policy");
        if (addition && deferred.ContainsKey(kind)) Table(kind);
        var schema = JsonSchema.FromText(Resource($"schema/{kind}.json"));
        JsonNode? document;
        try { document = JsonNode.Parse(content); }
        catch (JsonException)
        {
            var parser = new Parser(new StringReader(content));
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            document = ReadYaml(parser);
            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
        }
        if (!schema.Evaluate(document).IsValid) throw new InvalidDataException($"Invalid {kind} document.");
        var updates = document!.AsArray().Select(n => n!.AsObject()).ToDictionary(n => (string)n["id"]!);
        if (updates.Values.Any(r => r["version"] != null && (int)r["version"]! != 1)) throw new InvalidDataException("Unsupported data version.");
        if (!tables.TryGetValue(kind, out var table)) tables.Add(kind, table = []);
        List<Hazard> nextHazards = [];
        foreach (var (id, row) in updates)
        {
            if (addition && kind=="signals" && ((bool?)row["drive_safe"]==true ||
                (bool?)table.GetValueOrDefault(id)?["drive_safe"]==true))
                throw new InvalidDataException("SAFE-05");
            if (!addition && table.ContainsKey(id)) throw new InvalidDataException($"Duplicate {kind}/{id}");
            if (kind != "sources" && !tables["sources"].ContainsKey((string)row["source"]!))
                throw new InvalidDataException($"Unknown source for {id}");
            if (kind == "hazards")
            {
                string module = (string)row["module"]!;
                nextHazards.Add(new(module == "functional" ? ReadOnlyGuard.Functional : Convert.ToUInt16(module, 16),
                    Convert.ToUInt16((string)row["did"]!, 16), (string)row["action"]! == "block" ? HazardAction.Block : HazardAction.Caution));
            }
        }
        foreach (var (id, row) in updates) table[id] = row;
        hazards.AddRange(nextHazards);
    }
}
