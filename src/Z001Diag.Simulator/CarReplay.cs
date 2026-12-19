using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Simulator;

// Stage 7: answers as the real Zeekr 001 2024 answered on 19.12.2026 (tests/traces/car-2024-replay.json, VIN and F18C masked).
// The most frequent outcome per module and request is repeated; a timeout stays silent, a NACK is returned as NACK.
// Requests the car was never asked follow ISO 14229: 0x22 → NRC 0x31, 0x19 → NRC 0x12, 0x3E → positive.
public sealed class CarReplay
{
    private readonly Dictionary<(ushort, string), DiagReply?> physical = [];
    private readonly HashSet<ushort> present = [];
    public IReadOnlySet<ushort> Present => present;
    public string Vin { get; }

    public CarReplay(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var reply in root["functional"]!["3E00"]!.AsArray())
            present.Add(Convert.ToUInt16(reply!["sa"]!.ToString(), 16));
        foreach (var (key, outcomes) in root["physical"]!.AsObject())
        {
            var parts = key.Split(' ');
            ushort target = Convert.ToUInt16(parts[0], 16);
            string outcome = outcomes!.AsArray()[0]!["outcome"]!.ToString();
            DiagReply? reply = outcome switch
            {
                "timeout" => null,
                _ when outcome.StartsWith("nack ", StringComparison.Ordinal) => new(target, [], Convert.ToByte(outcome[5..], 16)),
                _ when outcome.StartsWith("foreign", StringComparison.Ordinal) => null,
                _ => new(target, Convert.FromHexString(outcome.Split(" > ")[^1]))
            };
            physical[(target, parts[1])] = reply;
            if (reply is { Bytes.Length: > 0 }) present.Add(target);
        }
        Vin = physical.TryGetValue((0x1001, "22F190"), out var vin) && vin is { Bytes.Length: 20 }
            ? System.Text.Encoding.ASCII.GetString(vin.Bytes, 3, 17) : "";
    }

    public IReadOnlyList<DiagReply> Next(ushort target, ReadOnlySpan<byte> uds)
    {
        string request = Convert.ToHexString(uds);
        if (target == ReadOnlyGuard.Functional)
            return uds is [0x3e, 0] ? present.Order().Select(a => new DiagReply(a, [0x7e, 0])).ToList() : [];
        if (physical.TryGetValue((target, request), out var known)) return known == null ? [] : [known];
        if (!present.Contains(target)) return [];
        switch (uds)
        {
            case [0x3e, 0]: return [new(target, [0x7e, 0])];
            case [0x3e, 0x80, ..]: return [];
            case [0x19, ..]: return [new(target, [0x7f, 0x19, 0x12])];
            case [0x22, ..] when uds.Length >= 3 && uds.Length % 2 == 1:
                List<byte> positive = [0x62];
                for (int i = 1; i < uds.Length; i += 2)
                    if (physical.TryGetValue((target, "22" + Convert.ToHexString(uds.Slice(i, 2))), out var single) &&
                        single is { Bytes: [0x62, ..] } bytes) positive.AddRange(bytes.Bytes[1..]);
                return [new(target, positive.Count > 1 ? positive.ToArray() : [0x7f, 0x22, 0x31])];
            default: return [new(target, [0x7f, uds.IsEmpty ? (byte)0 : uds[0], 0x11])];
        }
    }
}
