using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.Simulator;

public sealed class Vehicle : IDiagChannel
{
    private readonly JsonObject model;
    private readonly Dictionary<ushort, JsonObject> modules;
    private readonly Dictionary<ushort, DateTimeOffset> offline = [];
    private readonly Dictionary<ushort, DateTimeOffset> extended = [];
    private readonly ReadOnlyGuard guard;
    private readonly TimeProvider clock;
    public bool LowVoltage { get; set; }
    public string? Software { get; set; }
    public int ModuleCount => modules.Count;
    public string Vin => (string)model["vin"]!;
    public ushort Gateway { get; }
    public int Groups { get; }
    public Vehicle(Catalog data, string id, int? groups = null, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        model = data.Get("models", id);
        modules = model["modules"]!.AsArray().Concat(model["additional"]!.AsArray()).Select(n => data.Get("modules", (string)n!))
            .ToDictionary(n => Convert.ToUInt16((string)n["address"]!, 16));
        foreach (var (name, value) in model["fictional"]!.AsObject())
            modules.Add(Convert.ToUInt16((string)value!, 16), data.Get("modules", name));
        Gateway = Convert.ToUInt16((string)data.Get("modules", "VGM")["address"]!, 16);
        Groups = groups ?? (int)model["groups"]!;
        if (Groups is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(groups));
        guard = new(data.Hazards, _ => { });
    }

    public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        guard.Validate(request.ToFrame(0xe80, target).Encode(), false, 0xe80, new(true));
        return Task.FromResult(Respond(target, request.Uds.ToArray()));
    }

    public IReadOnlyList<DiagReply> Respond(ushort target, byte[] uds)
    {
        if (target != ReadOnlyGuard.Functional && !modules.ContainsKey(target)) return [new(target, [], 3)];
        List<DiagReply> result = [];
        foreach (var (address, module) in modules)
        {
            bool functional = target == ReadOnlyGuard.Functional;
            if (!functional && address != target || functional && (bool?)module["physical_only"] == true) continue;
            string name = (string)module["id"]!;
            if (functional && model["physical"]!.AsArray().Any(n => (string?)n == name)) continue;
            if (model["sleeping"]!.AsArray().Any(n => (string?)n == name) || offline.GetValueOrDefault(address) > clock.GetUtcNow()) continue;
            byte[]? reply = Answer(address, name, uds);
            if (reply != null) result.Add(new(address, reply));
        }
        return result;
    }

    private byte[]? Answer(ushort address, string name, byte[] uds)
    {
        byte sid = uds.Length == 0 ? (byte)0 : uds[0];
        if (uds.Length < 2) return [0x7f, sid, 0x13];
        switch (sid)
        {
            case 0x10 when uds[1] is 1 or 3:
                extended[address] = uds[1] == 3 ? clock.GetUtcNow().AddSeconds(5) : DateTimeOffset.MinValue;
                return [0x50, uds[1], 0, 50, 0, 50];
            case 0x3e:
                if (extended.GetValueOrDefault(address) > clock.GetUtcNow()) extended[address] = clock.GetUtcNow().AddSeconds(5);
                return uds[1] == 0x80 ? null : [0x7e, 0];
            case 0x19:
                var dtcs = model["dtcs"]![name]?.AsArray();
                if (uds[1] == 2 && uds.Length == 3)
                    return [0x59, 2, 0xff, .. (dtcs ?? []).Select(n => Convert.FromHexString((string)n!)).Where(b => (b[3] & uds[2]) != 0).SelectMany(b => b)];
                if (uds[1] is 4 or 6 && uds.Length == 6 && dtcs != null)
                    return [0x59, uds[1], .. uds[2..5], 9, .. Convert.FromHexString((string)model["snapshot"]!)];
                return [0x7f, sid, 0x12];
            case 0x22 when uds.Length >= 3 && uds.Length % 2 == 1:
                List<byte> result = [0x62];
                for (int i = 1; i < uds.Length; i += 2)
                {
                    string did = Convert.ToHexString(uds, i, 2);
                    if (name == (string?)model["danger_module"] && did == (string?)model["danger_did"])
                    { offline[address] = clock.GetUtcNow().AddSeconds(60); return null; }
                    string? value = (LowVoltage ? (string?)model["low"]![did] : null)
                        ?? (string?)model["by_module"]![name]?[did] ?? (string?)model["extra"]![did] ?? (string?)model["common"]![did] ?? (name == "BECM" ? (string?)model["signals"]![did] : null);
                    if (Software != null && value == (string?)model["common"]!["F189"] && value != null)
                        value = Convert.ToHexString(Encoding.ASCII.GetBytes(Software));
                    if (value == null) return [0x7f, sid, 0x31];
                    byte[] data = value switch
                    {
                        "session" => [extended.GetValueOrDefault(address) > clock.GetUtcNow() ? (byte)3 : (byte)1],
                        "vin" => Encoding.ASCII.GetBytes(name == (string?)model["foreign_module"] ? (string)model["foreign_vin"]! : Vin),
                        "serial" => Encoding.ASCII.GetBytes($"SIM-{name}-{address:X4}"),
                        "name" => Encoding.ASCII.GetBytes(name),
                        "groups" => Enumerable.Repeat(new byte[] { 0x0f, 0x46 }, Groups).SelectMany(x => x).ToArray(),
                        "temperatures" => [0x16, 0x44, 0x16, 0x12],
                        _ => Convert.FromHexString(value)
                    };
                    result.AddRange(uds[i..(i + 2)]); result.AddRange(data);
                }
                return result.ToArray();
            default: return [0x7f, sid, 0x11];
        }
    }
}
