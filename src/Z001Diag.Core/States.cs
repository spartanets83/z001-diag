using Z001Diag.Protocols;

namespace Z001Diag.Core;

/// <summary>One identifier in one state: the answer of every pass (hex without 62 and the identifier), or why there is none.</summary>
public sealed record StateValue(string Did, string[] Raw, string? Issue);

/// <summary>Everything the battery module answered in one state of the car (parked, ready, charging).</summary>
public sealed record StateShot(DateTime At, string Label, string Address, StateValue[] Values);

/// <summary>Changed: steady inside every state but different between them. Moving: changes inside a state. Same: no difference.</summary>
public enum StateKind { Changed, Moving, Same }

public sealed record StateRow(string Did, StateKind Kind, IReadOnlyDictionary<string, StateValue> Values, int[] Bytes);

// rc.11, BAT-14: contactors, insulation and temperatures of the 2024 battery module have no known identifiers yet.
// The same identifiers that already answered on this car are read twice in each state, then the states are compared.
// Only 0x22 with one identifier at a time, only while the car stands still; hazards are never read.
public sealed class StateReader(Catalog data, Connection link)
{
    public static readonly string[] Labels = ["parked", "ready", "charging"];
    public const int Passes = 2;
    public const string Unsupported = "stateUnsupported";

    public async Task<StateShot> Capture(string label, CancellationToken token, Action<int, int>? progress = null)
    {
        if (!Labels.Contains(label)) throw new ArgumentOutOfRangeException(nameof(label));
        var rows = data.Rows("states").ToArray();
        ushort target = Connection.Hex(rows[0]["module"]!.ToString());
        await link.Refresh(token);
        await link.EnsureStationary(token);
        if (link.Present(target) == null) await link.ReadAsync(target, ReadRequest.TesterPresent(), token);
        // The list was made on the 2024 battery module; no other module is asked.
        if (link.Present(target) != true) throw new InvalidOperationException(Unsupported);
        var dids = rows.Select(r => r["id"]!.ToString())
            .Where(did => !data.Hazards.Any(h => h.Target == target && h.Did == Connection.Hex(did))).ToArray();
        var answers = dids.ToDictionary(did => did, _ => new List<string>());
        Dictionary<string, string> issues = [];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int done = 0, silent = 0;
        for (int pass = 0; pass < Passes; pass++)
            foreach (var did in dids)
            {
                if (timer.ElapsedMilliseconds >= 1500)
                {
                    await link.Refresh(token);
                    timer.Restart();
                }
                await link.EnsureStationary(token);
                progress?.Invoke(done++, dids.Length * Passes);
                if (issues.ContainsKey(did)) continue;
                var id = Connection.Hex(did);
                var reply = (await link.ReadAsync(target, ReadRequest.Identifiers(id), token)).FirstOrDefault();
                if (reply?.Bytes is [0x62, var high, var low, ..] bytes && (high << 8 | low) == id && reply.Source == target)
                {
                    answers[did].Add(Convert.ToHexString(bytes[3..]));
                    silent = 0;
                }
                else
                {
                    issues[did] = reply?.Bytes is [0x7f, 0x22, var nrc] ? $"NRC {nrc:X2}" : reply?.Nack is byte nack ? $"NACK {nack:X2}" : "no-response";
                    if (issues[did] == "no-response" && ++silent >= LivePoll.SilentLimit) throw new InvalidOperationException(LivePoll.NoAnswer);
                }
            }
        progress?.Invoke(done, done);
        return new(DateTime.UtcNow, label, $"0x{target:X4}",
            dids.Select(did => new StateValue(did, answers[did].ToArray(), issues.GetValueOrDefault(did))).ToArray());
    }

    /// <summary>The latest shot of each state, compared byte by byte; what differs between the states comes first.</summary>
    public static List<StateRow> Compare(IEnumerable<StateShot> shots)
    {
        var latest = shots.GroupBy(s => s.Label).Select(g => g.MaxBy(s => s.At)!)
            .OrderBy(s => Array.IndexOf(Labels, s.Label)).ToArray();
        List<StateRow> rows = [];
        foreach (var did in latest.SelectMany(s => s.Values).Select(v => v.Did).Distinct().Order(StringComparer.Ordinal))
        {
            var values = latest.Select(s => (s.Label, Value: s.Values.FirstOrDefault(v => v.Did == did)))
                .Where(x => x.Value != null).ToDictionary(x => x.Label, x => x.Value!);
            var read = values.Values.Where(v => v.Raw.Length > 0).ToArray();
            // Answered in one state and refused in another is a difference too.
            bool partly = read.Length > 0 && read.Length < values.Count;
            var all = read.SelectMany(v => v.Raw).ToArray();
            int length = all.Length == 0 ? 0 : all.Max(r => r.Length / 2);
            string Byte(string raw, int i) => raw.Length >= 2 * i + 2 ? raw.Substring(2 * i, 2) : "";
            List<int> steady = [], restless = [];
            for (int i = 0; i < length; i++)
            {
                if (read.Any(v => v.Raw.Select(r => Byte(r, i)).Distinct().Count() > 1)) restless.Add(i);
                else if (read.Select(v => Byte(v.Raw[0], i)).Distinct().Count() > 1) steady.Add(i);
            }
            rows.Add(new(did, partly || steady.Count > 0 ? StateKind.Changed : restless.Count > 0 ? StateKind.Moving : StateKind.Same,
                values, steady.Count > 0 ? steady.ToArray() : restless.ToArray()));
        }
        return rows.OrderBy(r => r.Kind).ThenBy(r => r.Bytes.Length).ThenBy(r => r.Did, StringComparer.Ordinal).ToList();
    }

    public static string Csv(Catalog data, IEnumerable<StateRow> rows, bool russian)
    {
        static string Cell(string text) => text.IndexOfAny([';', '"', '\n', '\r']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
        var lines = rows.Select(r => string.Join(";", new[] { r.Did, r.Kind.ToString().ToLowerInvariant(), string.Join(" ", r.Bytes) }
            .Concat(Labels.Select(l => r.Values.TryGetValue(l, out var v) ? v.Raw.Length > 0 ? string.Join(" | ", v.Raw) : v.Issue ?? "" : ""))
            .Append(Name(data, r.Did, russian) ?? "").Select(Cell)));
        return "did;kind;bytes;" + string.Join(";", Labels) + ";name\n" + string.Join("\n", lines) + "\n";
    }

    public static string? Name(Catalog data, string did, bool russian) => (string?)data.Find("states", did)?[russian ? "ru" : "en"];
}
