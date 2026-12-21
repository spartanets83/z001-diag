using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;
using static Z001Diag.Core.Connection;

namespace Z001Diag.Core;

public sealed record GroupProbe(string Request,string Response);
public sealed record Field(string Address, string Did, string Raw, string Value, DateTime At,
    string Confidence, string? Unit = null, byte? Nrc = null, byte? Nack = null, bool Missing = false, byte? AmbiguousNrc = null, GroupProbe? Probe = null);
public sealed record Module(string Name, string Address, string Status, bool Physical, bool Functional,
    bool Foreign = false, int? Errors = null)
{
    public bool Responded => Physical || Functional;
}
public sealed record Passport(string Vin, string Profile, string Model, int? Year, string Drive, int? Groups,
    string? Chemistry, int? Capacity, int? Voltage, string? Software, string? Odometer, int Blocks, int Errors,
    bool Complete, DateTime Date, int Confidence, string[] Reasons);
public sealed record Change(string Address, string Kind, string? Did = null, string? Before = null, string? After = null);
public sealed record ProgressInfo(int Done, int Total, int Seconds);

public sealed class Inspection(Catalog data, IDiagChannel channel, string vin, ushort gateway, string? manual = null)
{
    private readonly JsonObject rules = data.Get("identity", "sea");
    public List<Module> Modules { get; } = [];
    public List<Field> Fields { get; } = [];
    public bool IncludeFaults { get; init; }=true;
    /// <summary>rc.9: after the fault scan, read the snapshot and counters of every fault and history code.</summary>
    public bool ReadSnapshots { get; init; }
    public Action<FaultDetails>? SaveDetails { get; init; }
    public FaultReader? Reader { get; init; }
    public Func<string,string,int>? BeginCheck { get; init; }
    public FaultCheck? Check { get; private set; }
    public Action<FaultCheck>? EndCheck { get; init; }
    public Passport? Result { get; private set; }
    public Action<Module> SaveModule { get; init; } = _ => { };
    public Action<Field> SaveField { get; init; } = _ => { };
    public Action<ProgressInfo> Progress { get; init; } = _ => { };
    private readonly Stopwatch timer = new();
    private int done, total;
    private static string Address(ushort address) => $"0x{address:X4}";
    private string Rule(string key) => (string)rules[key]!;
    private string[] Set(string key) => rules[key]!.AsArray().Select(v => (string)v!).ToArray();
    private int? Year => vin.Length == 17 ? (int?)rules["year_codes"]![vin[9].ToString()] : null;
    private string Predicted()
    {
        if (manual != null) return manual;
        var prefix = rules["prefixes"]!.AsObject().FirstOrDefault(p => vin.StartsWith(p.Key,StringComparison.Ordinal));
        return (string?)data.Rows("vehicles").FirstOrDefault(r => prefix.Value != null &&
            ((string)r["id"]!).StartsWith(prefix.Value.ToString(), StringComparison.Ordinal) &&
            r["years"]!.AsArray().Any(y => (int)y! == Year))?["id"] ?? "sea";
    }

    private async Task<DiagReply?> Read(ushort address, ReadRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (channel is Connection connection)
        {
            if (timer.Elapsed.TotalSeconds - lastCheck >= 5)
            {
                await connection.Refresh(token);
                lastCheck = timer.Elapsed.TotalSeconds;
            }
            await connection.EnsureStationary(token);
        }
        var result = await channel.ReadAsync(address, request, token);
        done++;
        Progress(new(done,total,(int)Math.Ceiling(timer.Elapsed.TotalSeconds * Math.Max(0,total-done)/done)));
        return result.FirstOrDefault();
    }
    private double lastCheck;

    private IEnumerable<JsonObject> MileageSignals()=>rules["mileage_signals"]!.AsArray()
        .Select(id=>data.Get("signals",id!.ToString()));

    private async Task<Field> Identifier(ushort address, string did, CancellationToken token)
    {
        byte? suspect = null;
        void Flag(ushort source, ushort[] dids, byte code)
        {
            if (address != source || dids[^1] != Hex(did)) return;
            suspect = code;
            foreach (ushort previous in dids[..^1])
            {
                int i = Fields.FindLastIndex(f => f.Address == Address(source) && Hex(f.Did) == previous && f.Missing);
                if (i < 0) continue;
                Fields[i] = Fields[i] with { AmbiguousNrc = code };
                SaveField(Fields[i]);
            }
        }
        var link = channel as Connection;
        if (link != null) link.Ambiguous += Flag;
        DiagReply? reply;
        try { reply = await Read(address, ReadRequest.Identifiers(Hex(did)), token); }
        finally { if (link != null) link.Ambiguous -= Flag; }
        return Store(address,did,reply,suspect);
    }

    private Field Store(ushort address,string did,DiagReply? reply,byte? suspect=null)
    {
        byte[] raw = reply?.Bytes is [0x62, _, _, ..] bytes ? bytes[3..] : [];
        string hex = Convert.ToHexString(raw);
        string text = raw.All(b => b is >= 32 and <= 126) ? Encoding.ASCII.GetString(raw) : hex;
        string? unit = null;
        if (raw.Length > 0)
        {
            if (MileageSignals().FirstOrDefault(s=>s["did"]!.ToString()==did) is {} signal)
            {
                text = Decoder.Decode(Decoder.ForModule(signal, Address(address)), raw).Value?.ToString() ?? hex;
                if (raw.Length==(int?)signal["len"]) unit = (string?)signal["unit"];
            }
            if (did == Rule("release") && text.Length % 2 == 0 && text.All(Uri.IsHexDigit)
                && Convert.FromHexString(text).All(b => b is >= 32 and <= 126)) text = Encoding.ASCII.GetString(Convert.FromHexString(text));
            if (address == gateway && rules["config"]?[did]?[hex[..2]] is JsonNode label) text = label + " " + hex[2..];
            if (PartNumbers.Text(rules, did, raw) is { } part) text = part;
        }
        byte? nrc = reply?.Bytes is [0x7f, _, var n] ? n : null;
        if (nrc.HasValue) text = Decoder.DescribeNrc(nrc.Value);
        var field = new Field(Address(address),did,hex,text,DateTime.UtcNow,"experimental",unit,nrc,reply?.Nack,reply == null,suspect);
        Fields.Add(field);
        SaveField(field);
        return field;
    }

    public bool ProbeGroups { get; init; }=true;
    private async Task Identify(ushort address,string[] dids,IdentityCache? cache,CancellationToken token,
        HashSet<string>? priority=null)
    {
        var link=channel as Connection;
        var dynamicDids=Set("volatile").Concat(MileageSignals().Select(s=>s["did"]!.ToString()))
            .Append(Rule("groups")).ToHashSet();
        int Length(string did)=>(int?)data.Find("dids",did)?["len"] ??
            (int?)MileageSignals().FirstOrDefault(s=>s["did"]!.ToString()==did)?["len"] ?? 0;
        bool Active()=>cache!=null && link?.CachedIdentity==cache && vin.Length==17 && link.Vin==vin;
        bool Cached(string did)=>Active() && cache!.Values.ContainsKey((address,did));
        var singleOnly=link?.SingleOnly??[];
        bool Disabled()=>!channel.CanProbe(address) || singleOnly.Contains(address) || (link!=null && link.CachedIdentity!=cache);
        void Advance(int count)
        {
            done+=count;
            Progress(new(done,total,(int)Math.Ceiling(timer.Elapsed.TotalSeconds*Math.Max(0,total-done)/done)));
        }
        async Task<Field> Single(string did)
        {
            token.ThrowIfCancellationRequested();
            if(link is {Stop:true}) await link.EnsureStationary(token);
            if(Cached(did))
            {
                var old=cache!.Values[(address,did)];
                Fields.Add(old);
                SaveField(old);
                Advance(1);
                return old;
            }
            var field=await Identifier(address,did,token);
            if(Active() && !dynamicDids.Contains(did) && field.Raw.Length>0 &&
               (Length(did)==0 || field.Raw.Length==2*Length(did)))
                cache!.Values[(address,did)]=field;
            return field;
        }

        Field? anchor=null;
        List<string> pending=[];
        foreach(string did in dids)
        {
            if(priority!=null && ProbeGroups && !priority.Contains(did) && !Cached(did))
            {
                pending.Add(did);
                continue;
            }
            var field=await Single(did);
            if(anchor==null && !Disabled() && Length(did)>0 && field.Raw.Length==2*Length(did) &&
                field.Nrc==null && field.Nack==null && !field.Missing)anchor=field;
        }
        int failures=0;
        bool calibrated=false;
        for(int i=0;i<pending.Count;)
        {
            bool calibrate=!calibrated;
            var batch=pending.Skip(i).Take(calibrate?7:8).ToArray();
            i+=batch.Length;
            if(anchor!=null && !Disabled() && (calibrate || batch.Length>1))
            {
                // The anchor goes last so a first-DID-only ECU cannot pass calibration.
                var ids=calibrate?batch.Append(anchor.Did):batch;
                var request=ReadRequest.Identifiers(ids.Select(Hex).ToArray());
                var reply=await Read(address,request,token);
                bool valid=reply!=null && reply.Source==address && reply.Nack==null && !Disabled();
                bool unsupported=valid && reply!.Bytes is [0x7f,0x22,0x31];
                bool exact=valid && calibrate &&
                    Convert.ToHexString(reply!.Bytes)=="62"+anchor.Did+anchor.Raw;
                if(exact || (!calibrate && unsupported))
                {
                    calibrated=true;
                    link?.Unsupported(address,batch.Select(Hex).ToArray());
                    var proof=new GroupProbe(Convert.ToHexString(request.Uds),Convert.ToHexString(reply!.Bytes));
                    var at=DateTime.UtcNow;
                    foreach(string did in batch)
                    {
                        var field=new Field(Address(address),did,"",Decoder.DescribeNrc(0x31),at,
                            "experimental",Nrc:0x31,Probe:proof);
                        Fields.Add(field);
                        SaveField(field);
                    }
                    Advance(batch.Length-1);
                    continue;
                }
                total++;
                if((calibrate && unsupported) || ++failures>=3)singleOnly.Add(address);
            }
            foreach(string did in batch)await Single(did);
        }
    }

    public async Task<Passport> Run(bool full, CancellationToken token)
    {
        if (channel is Connection initial) await initial.EnsureStationary(token);
        timer.Start();
        string profile = Predicted();
        var vehicle = data.Get("vehicles",profile);
        int year = (manual == null ? Year : null) ?? (int)vehicle["years"]![0]!;
        var functional = (await channel.ReadAsync(ReadOnlyGuard.Functional, ReadRequest.TesterPresent(), token))
            .Where(r => r.Bytes is [0x7e,0] && r.Source is >= 0x1000 and < ReadOnlyGuard.Functional)
            .Select(r => r.Source).ToHashSet();
        var modules = data.Rows("modules").Where(m => m["address"] != null).ToArray();
        var common = Set("common").Concat(vehicle["identification_dids"]!.AsArray().Select(n => (string)n!)).Distinct().ToArray();
        var extra = Set("gateway").Concat(rules["config"]!.AsObject().Select(k => k.Key)).Except(common).ToArray();
        total = modules.Length + 1 + (full ? (common.Length + 1) * functional.Count + extra.Length : 0);
        foreach (var m in modules)
        {
            ushort address = Hex((string)m["address"]!);
            bool seen = functional.Remove(address);
            bool expected = profile == "sea" || m["years"]!.AsArray().Any(y => (int)y! == year);
            bool physical = expected && (await Read(address,ReadRequest.TesterPresent(),token))?.Bytes is [0x7e,0];
            bool optional = (bool?)m["optional"] == true;
            Add(new((string)m["id"]!, Address(address), !expected ? seen ? "unknown" : "not-equipped" :
                seen || physical ? "responded" : optional ? "not-equipped" : "no-response",physical,seen));
        }
        foreach (ushort address in functional.Order()) Add(new(Address(address),Address(address),"unknown",false,true));
        bool Has(string key) => Modules.Any(m => m.Name == Rule(key) && m.Responded);
        int? groups = null;
        var batteryRow = data.Get("modules", Rule("battery"));
        string? batteryAddress = Modules.Any(m => m.Address == (string?)batteryRow["address"] && m.Responded) ? (string?)batteryRow["address"]
            : batteryRow["alternate"] is { } alternate && Modules.Any(m => m.Address == alternate.ToString() && m.Responded) ? alternate.ToString() : null;
        if (batteryAddress != null)
        {
            ushort target = Hex(batteryAddress);
            var cells = await Identifier(target,Rule("groups"),token);
            var layout = data.Rows("signals").FirstOrDefault(r => (string?)r["did"] == Rule("groups") && r["repeat"] != null);
            if (cells.Raw.Length > 0 && layout != null && Decoder.Decode(Decoder.ForModule(layout, batteryAddress),
                    Convert.FromHexString(cells.Raw)) is { Status: ReadingStatus.Value, Value: List<object?> { Count: > 0 } list })
                groups = list.Count;
            else if (cells.Raw.Length > 0 && cells.Raw.Length % 4 == 0) groups = cells.Raw.Length / 4;
        }
        int count = Modules.Count(m => m.Responded);
        total = done + (full ? (common.Length + 1) * count + extra.Length : 0);
        var mileage=MileageSignals().ToArray();
        string[] Identification(ushort address)
        {
            var distances=mileage.Where(s=>s["modules"]!.AsArray().Any(m=>Hex(m!.ToString())==address))
                .Select(s=>s["did"]!.ToString());
            return (address==gateway?common.Concat(extra):common).Concat(distances).Distinct()
                .Where(did=>!data.Hazards.Any(h=>h.Target==address && h.Did==Hex(did))).ToArray();
        }
        var cache=(channel as Connection)?.BeginIdentity(string.Join("|",vin,profile,gateway,
            string.Join(",",Modules.Where(m=>m.Responded).Select(m=>m.Address).Order())));
        if (!full)
        {
            var summary = Set("gateway").Append(Rule("vin")).Concat(rules["config"]!.AsObject().Select(k=>k.Key)).Distinct().ToList();
            total += summary.Count;
            await Identify(gateway,summary.ToArray(),cache,token);
        }
        else
        {
            var priority=Set("priority").Concat(vehicle["identification_dids"]!.AsArray().Select(x=>x!.ToString()))
                .Concat(mileage.Select(x=>x["did"]!.ToString())).ToHashSet();
            total=done+Modules.Where(m=>m.Responded).Sum(m=>Identification(Hex(m.Address)).Length);
            for (int i = 0; i < Modules.Count; i++)
            {
                var module = Modules[i];
                if (!module.Responded) continue;
                ushort address = Hex(module.Address);
                int start=Fields.Count;
                await Identify(address,Identification(address),cache,token,address==gateway?priority.Concat(extra).ToHashSet():priority);
                if(vin.Length==17 && Fields.Skip(start).Any(value=>value.Did==Rule("vin") &&
                    value.Raw.Length==34 && value.Value!=vin && PartNumbers.Written(value.Raw)))module=module with {Foreign=true};
                Modules[i]=module;
                SaveModule(module);
            }
            if (IncludeFaults)
            {
                Check=new(BeginCheck?.Invoke(vin,profile)??0,vin,profile,DateTime.UtcNow);
                var reader=Reader??new FaultReader(data,channel);
                reader.Progress=p=>Progress(new(done+p.Done,done+p.Total,p.Seconds));
                try
                {
                    await reader.Scan(Check,Modules,token);
                    done+=Modules.Count;
                    if (ReadSnapshots)
                    {
                        int before=done;
                        reader.Progress=p=>Progress(new(before+p.Done,before+p.Total,p.Seconds));
                        await reader.Snapshots(Check,SaveDetails,token);
                    }
                }
                finally { EndCheck?.Invoke(Check); }
                for (int i=0;i<Modules.Count;i++)
                {
                    if (Check.Modules[i].Available==null) continue;
                    Modules[i]=Modules[i] with { Errors=Check.Codes.Count(c=>c.Address==Modules[i].Address && c.IsFault) };
                    SaveModule(Modules[i]);
                }
            }
        }
        List<string> reasons = [];
        if (manual != null) reasons.Add("manual");
        if (Year != null) reasons.Add("year");
        if (profile != "sea" && manual == null) reasons.Add("wmi");
        if (Modules.Count(m => m.Status == "responded") >= 10) reasons.Add("modules");
        if (Has("front")) reasons.Add("front");
        if (groups.HasValue && rules["expected_groups"]![profile]?.AsArray().Any(g => (int)g! == groups) == true)
            reasons.Add("groups");
        if (profile == "sea") reasons.Add("unknown");
        if (groups.HasValue && profile != "sea" && !reasons.Contains("groups")) reasons.Add("conflict");
        var pack = data.Rows("packs").FirstOrDefault(p => (string?)p["id"] == (string?)vehicle["battery"]);
        string? GatewayField(string key) => Fields.FirstOrDefault(f => f.Address == Address(gateway) &&
            f.Did == Rule(key) && f.Raw.Length > 0 && !string.IsNullOrWhiteSpace(f.Value))?.Value?.Trim();
        Progress(new(done,done,0));
        return Result = new(vin,profile,(string)vehicle["model"]!,Year,Has("front") ? "AWD" : "RWD?",groups,
            (string?)pack?["chemistry"],(int?)pack?["nominal_kwh"],(int?)pack?["voltage_class"],
            GatewayField("release"),GatewayField("odometer"),count,Modules.Sum(m => m.Errors ?? 0),
            full && (!IncludeFaults || Check?.State=="complete") && Fields.All(f => !f.Missing),
            DateTime.UtcNow,profile == "sea" ? 0 : reasons.Contains("conflict") ? 35 : Math.Min(95,reasons.Count*19),reasons.ToArray());
    }
    private void Add(Module module) { Modules.Add(module); SaveModule(module); }

    public static IEnumerable<Change> Compare(Catalog data, Passport a, Passport b, List<Module> before, List<Module> after,
        List<Field> oldFields, List<Field> newFields)
    {
        if (a.Vin.Length != 17 || a.Vin != b.Vin) throw new ArgumentException(nameof(Passport.Vin));
        var rules = data.Get("identity","sea");
        var versions = rules["software"]!.AsArray().Select(n => (string)n!).ToHashSet();
        string serial = (string)rules["serial"]!;
        foreach (var (name,left,right) in new (string,string?,string?)[]
        {
            ("profile",a.Profile,b.Profile),("drive",a.Drive,b.Drive),("groups",a.Groups?.ToString(),b.Groups?.ToString()),
            ("battery",a.Chemistry,b.Chemistry),("software",a.Software,b.Software)
        })
            if (left != null && right != null && left != right) yield return new("",name,null,left,right);
        var previous = before.Where(m=>m.Responded).Select(m=>m.Address).ToHashSet();
        var current = after.Where(m=>m.Responded).Select(m=>m.Address).ToHashSet();
        if (a.Complete) foreach (string addr in current.Except(previous)) yield return new(addr,"appeared");
        if (b.Complete) foreach (string addr in previous.Except(current)) yield return new(addr,"disappeared");
        var map = oldFields.Where(x=>x.Raw.Length>0).ToDictionary(f=>(f.Address,f.Did));
        foreach (var f in newFields.Where(x=>x.Raw.Length>0 && (versions.Contains(x.Did) || x.Did == serial)))
            if (map.TryGetValue((f.Address,f.Did),out var old) && old.Raw != f.Raw)
                yield return new(f.Address,f.Did == serial ? "replaced" : "updated",f.Did,old.Value,f.Value);
    }
}
