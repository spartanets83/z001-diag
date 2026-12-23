using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.Simulator;

public enum MultiRead { Iso, Strict, Reject, FirstOnly }

public sealed class Vehicle : IDiagChannel
{
    private readonly Catalog catalog;
    public Charging? Charge {get;set;}
    public Timeline? Timeline { get; set; }
    public bool Changed { get; set; }
    public MultiRead DefaultRead {get;init;}
    public Dictionary<string,MultiRead> Reads {get;}=[];
    public bool Stress { get; set; }

    internal bool Pending(ushort address, ReadOnlySpan<byte> uds) => uds is [0x19,2,_] &&
        modules.TryGetValue(address,out var row) && (bool?)catalog.Find("scenario",(string)row["id"]!)?["pending"]==true;

    private byte[] Dtc(string name,byte[] uds)
    {
        var config=catalog.Find("scenario",name);
        byte Byte(string key,byte fallback=0) => (string?)config?[key] is string value ? Convert.ToByte(value,16) : fallback;
        byte mask=Stress?(byte)255:Byte("mask",255);
        IEnumerable<byte[]> Rows(JsonNode? list) => (list?.AsArray()??[]).Select(x=>Convert.FromHexString((string)x!));
        var codes=(Changed && config?["changed"]!=null ? Rows(config["changed"]) :
            Rows(model["dtcs"]![name]).Concat(Rows(config?["codes"]))).Concat(Stress?Rows(config?["stress"]):[])
            .Select(row=>AfterClear(name,row)).ToList();
        var records=Rows(config?["records"]).ToList();
        var first=codes.FirstOrDefault();
        switch (uds[1])
        {
            case 2 when uds.Length==3:
                return [0x59,2,mask,..codes.Where(b=>(b[3]&mask&uds[2])!=0).SelectMany(b=>b)];
            case 10 when ((bool?)config?["unsupported"]!=true):
                byte[] extra=config?["supported_only"] is {} value ? Convert.FromHexString((string)value!) : [];
                return [0x59,10,mask,..codes.SelectMany(b=>b),..extra];
            case 21:
                return [0x59,21,mask,..Rows(config?["permanent"]).SelectMany(b=>b)];
            case 3:
                return [0x59,3,..records.SelectMany(r=>first![..3].Append(r[0]))];
            case 4 or 6 when uds.Length==6:
                var found=codes.Find(b=>b.AsSpan(0,3).SequenceEqual(uds.AsSpan(2,3)));
                if (found==null) return [0x7f,0x19,0x31];
                byte[] body=found!=first ? [] : uds[1]==4
                    ? records.Where(r=>uds[5]==255 || r[0]==uds[5]).SelectMany(r=>r).ToArray()
                    : Convert.FromHexString((string?)config?["extended"]??"");
                return [0x59,uds[1],..found,..body];
            case 20:
                return [0x59,20,..codes.SelectMany(b=>b[..3].Append(Byte("counter")))];
            default: return [0x7f,0x19,0x12];
        }
    }

    /// <summary>rc.10: what a module answers to 0x14: 0 (accepts), 0x7F (only in the extended session) or another NRC.</summary>
    public Dictionary<string,byte> ClearAnswers {get;}=[];
    /// <summary>The number of 0x14 requests each module received, to prove that none is repeated.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string,int> ClearRequests {get;}=[];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,bool> cleared=[];

    // ISO 14229-1 D.2: after 0x14 a code is "test not completed" (0x50) until its test runs; a present fault fails again.
    private byte[] AfterClear(string name,byte[] row) =>
        !cleared.ContainsKey(name) || (row[3]&1)!=0 ? row : [..row[..3],0x50];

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
        catalog = data;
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
                return Dtc(name,uds);
            case 0x14:
                ClearRequests.AddOrUpdate(name,1,(_,count)=>count+1);
                if (uds is not [_,0xff,0xff,0xff]) return [0x7f,sid,0x31];
                byte refusal=ClearAnswers.GetValueOrDefault(name);
                if (refusal!=0 && !(refusal==0x7f && extended.GetValueOrDefault(address)>clock.GetUtcNow())) return [0x7f,sid,refusal];
                cleared[name]=true;
                return [0x54];
            case 0x24 when uds.Length == 3:
                var scale = (string?)model["scales"]?[name]?[Convert.ToHexString(uds, 1, 2)];
                return scale == null ? [0x7f, sid, 0x31] : [0x64, uds[1], uds[2], .. Convert.FromHexString(scale)];
            case 0x22 when uds.Length >= 3 && uds.Length % 2 == 1:
                var mode=Reads.GetValueOrDefault(name,DefaultRead);
                if(uds.Length>3 && mode==MultiRead.Reject)return [0x7f,sid,0x13];
                if(mode==MultiRead.FirstOnly)uds=uds[..3];
                List<byte> result = [0x62];
                for (int i = 1; i < uds.Length; i += 2)
                {
                    string did = Convert.ToHexString(uds, i, 2);
                    if (name == (string?)model["danger_module"] && did == (string?)model["danger_did"])
                    { offline[address] = clock.GetUtcNow().AddSeconds((int?)model["drop_seconds"]??60); return null; }
                    var lab = model["lab"]!;
                    if (name == (string)lab["module"]! && did == (string?)lab["drop"])
                    {
                        offline[address]=clock.GetUtcNow().AddSeconds((int)lab["recovery"]!);
                        return null;
                    }
                    if (name == (string)lab["module"]! && did == (string)lab["extended"]! &&
                        extended.GetValueOrDefault(address) <= clock.GetUtcNow()) return [0x7f,sid,0x7e];
                    string? value = (LowVoltage ? (string?)model["low"]![did] : null) ?? Charge?.Get(address,did) ?? (name == "BECM" && (string?)model["signals"]![did] == "groups" ? "groups" : Timeline?.Get(address,did))
                        ?? (name == (string)lab["module"]! ? (string?)lab["values"]![did] : null)
                        ?? (LowVoltage ? (string?)model["low"]![did] : null)
                        ?? (string?)model["by_module"]![name]?[did] ?? (string?)model["extra"]![did] ?? (string?)model["common"]![did] ?? (name == "BECM" ? (string?)model["signals"]![did] : null);
                    if (Software != null && did == (string?)model["software_did"])
                        value = Convert.ToHexString(Encoding.ASCII.GetBytes(Software));
                    if(value==null && mode==MultiRead.Iso)continue;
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
                return result.Count==1?[0x7f,sid,0x31]:result.ToArray();
            default: return [0x7f, sid, 0x11];
        }
    }
}
