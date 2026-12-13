using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using YamlDotNet.Serialization;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public sealed class Catalog
{
    private static readonly Assembly Assembly = typeof(Catalog).Assembly;
    private readonly Dictionary<string, Dictionary<string, JsonObject>> tables = [];
    private readonly List<Hazard> hazards = [];
    public IReadOnlyList<Hazard> Hazards => hazards.AsReadOnly();
    public IEnumerable<JsonObject> Rows(string kind) => tables[kind].Values;
    public JsonObject Get(string kind, string id) => tables[kind][id];

    public Catalog(string? additions = null, Action<string>? warning = null)
    {
        var resources = Assembly.GetManifestResourceNames().Where(n => n.StartsWith("data/", StringComparison.Ordinal))
            .OrderBy(n => n != "data/sources.yaml").ThenBy(n => n, StringComparer.Ordinal);
        foreach (var resource in resources)
            Load(resource[5..].Replace('\\', '/'), Resource(resource), false);
        if (additions is null || !Directory.Exists(additions)) return;
        foreach (string file in Directory.GetFiles(additions, "*.yaml", SearchOption.AllDirectories)
                     .OrderBy(p => Path.GetFileName(p) != "sources.yaml").ThenBy(p => p, StringComparer.Ordinal))
        {
            try { Load(Path.GetRelativePath(additions, file).Replace('\\', '/'), File.ReadAllText(file), true); }
            catch (Exception e) when (e is IOException or ArgumentException or FormatException or InvalidDataException
                                          or YamlDotNet.Core.YamlException or JsonException or InvalidOperationException)
            { warning?.Invoke($"{file}: {e.Message}"); }
        }
    }

    private static string Resource(string name)
    {
        using var stream = Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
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
        var schema = JsonSchema.FromText(Resource($"schema/{kind}.json"));
        JsonNode? document;
        try { document = JsonNode.Parse(content); }
        catch (JsonException)
        {
            var yaml = new DeserializerBuilder().WithDuplicateKeyChecking().WithAttemptingUnquotedStringTypeDeserialization().Build();
            var value = yaml.Deserialize<object>(content);
            document = JsonNode.Parse(new SerializerBuilder().JsonCompatible().Build().Serialize(value));
        }
        if (!schema.Evaluate(document).IsValid) throw new InvalidDataException($"Invalid {kind} document.");
        var updates = document!.AsArray().Select(n => n!.AsObject()).ToDictionary(n => (string)n["id"]!);
        if (!tables.TryGetValue(kind, out var table)) tables.Add(kind, table = []);
        List<Hazard> nextHazards = [];
        foreach (var (id, row) in updates)
        {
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
