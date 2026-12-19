using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public record Probe(ushort Address,ushort? Did,string State,string Raw,DateTime At,string? Scaling=null,double? Recovery=null);
public sealed class Survey
{
    public ushort Target { get; init; }
    public bool Addresses { get; init; }
    public bool Cautious { get; init; } = true;
    public ushort[] Items { get; init; } = [];
    public List<Probe> Results { get; init; } = [];
    public static ushort[] Parse(string input)
    {
        var ids = new HashSet<ushort>();
        foreach (var part in input.Split([',',';',' ','\n','\r'],StringSplitOptions.RemoveEmptyEntries))
        {
            var bounds=part.Split('-');
            if (bounds.Length>2) throw new FormatException();
            int first=Connection.Hex(bounds[0]),last=Connection.Hex(bounds[^1]);
            if (first>last) throw new FormatException();
            for(int i=first;i<=last;i++) ids.Add((ushort)i);
        }
        if (ids.Count==0) throw new FormatException();
        return ids.ToArray();
    }

    public static Survey AddressList() => new(){Addresses=true,Items=Enumerable.Range(0x1000,4095).Select(i=>(ushort)i).ToArray()};
    public static ushort[] From(Catalog catalog,ushort target) => catalog.Rows("signals")
        .Where(r=>r["modules"]!.AsArray().Any(n=>Connection.Hex(n!.ToString())==target))
        .Select(r=>Connection.Hex(r["did"]!.ToString())).Distinct().ToArray();
}

public sealed partial class Connection
{
    private readonly HashSet<(ushort,ushort)> localBlocks=[];
    private readonly HashSet<ushort> noScaling=[];

    public async Task CheckResearch(bool confirmed,CancellationToken token)
    {
        if (!confirmed) throw new GuardViolation("researchConsent");
        if (Moving) throw new GuardViolation("researchMoving");
        var initial=channel ?? throw new GuardViolation("researchLink");
        await Refresh(token);
        if (channel!=initial) throw new GuardViolation("researchLink");
        if (Moving) throw new GuardViolation("researchMoving");
        if (SpeedLost || Status.Speed is not 0 || Status.Park==false)
            throw new GuardViolation("researchPark");
        if (Status.Volts==null || Status.Volts<Safety.Stop)
            throw new GuardViolation("researchVoltage");
    }

    public async Task Investigate(Survey plan,bool confirmed,string additions,Action<Probe> save,CancellationToken cancel)
    {
        if (!plan.Addresses && plan.Target is <0x1000 or >=0x1fff)
            throw new GuardViolation("researchTarget");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(60));
        var token=limit.Token;
        var link=channel ?? throw new GuardViolation("researchLink");
        var safety=Stopwatch.StartNew();
        async Task Check()
        {
            await CheckResearch(confirmed,token);
            if (channel!=link) throw new GuardViolation("researchLink");
            safety.Restart();
        }
        await Check();
        var context=new OperationContext(true,Research:true,Consent:true,ParkingConfirmed:confirmed);
        async Task<DiagReply?> Send(ushort ecu,ReadRequest request,int timeout=1000)
        {
            if (Moving) throw new GuardViolation("researchMoving");
            if (channel!=link) throw new GuardViolation("researchLink");
            return (await link.ExecuteAsync(ecu,request,RequestPriority.Research,context,token,timeout)).FirstOrDefault();
        }
        async Task<bool> Alive(ushort ecu) => (await Send(ecu,ReadRequest.TesterPresent()))?.Bytes is [0x7e,0,..];
        var known=Survey.From(data,plan.Target).Concat(data.Rows("dids").Select(d=>Hex(d["did"]!.ToString()))).ToHashSet();
        int empty=0;
        if (!plan.Addresses && plan.Cautious && (!await Alive(Gateway) || !await Alive(plan.Target)))
            throw new GuardViolation("researchLink");
        void Add(Probe item) { plan.Results.Add(item); save(item); }
        foreach(var id in plan.Items.Skip(plan.Results.Count))
        {
            token.ThrowIfCancellationRequested();
            if (safety.ElapsedMilliseconds>=1500) await Check();
            if (plan.Addresses)
            {
                if (id is <0x1000 or >=0x1fff) throw new GuardViolation("RES-03");
                Add(new(id,null,await Alive(id)?"responded":"no-response","",DateTime.UtcNow));
                continue;
            }
            ushort target=plan.Target;
            if (known.Contains(id) || localBlocks.Contains((target,id)) || data.Hazards.Any(h=>h.Target==target && h.Did==id))
            {
                Add(new(target,id,"skipped","",DateTime.UtcNow));
                continue;
            }
            if (plan.Cautious) { await Task.Delay(1000,token); await Check(); }
            // Stage 7: only silence shortens the wait; a refusal (NRC) proves the module is alive. The 2024 BMU answered
            // 0x22 4837 (0.4 kB) after 0.68 s, so the old 250 ms after eight refusals lost the answer.
            var reply=await Send(target,ReadRequest.Identifiers(id),empty>=8?250:DiagnosticChannel.ResearchTimeoutMs);
            var bytes=reply?.Bytes??[];
            string state=bytes is [0x62,_,_,..]?"responded":bytes is [0x7f,0x22,var code]?$"NRC {code:X2}":"no-response";
            empty=state=="no-response"?empty+1:0;
            var result=new Probe(target,id,state,Convert.ToHexString(bytes),DateTime.UtcNow);
            if (plan.Cautious)
            {
                // RES-02: a module that stays silent right after the read stops the search. With the longer research wait a slow
                // answer is no longer mistaken for a dropped module.
                bool module=await Alive(target),gateway=await Alive(Gateway);
                if (!module || !gateway)
                {
                    localBlocks.Add((target,id));
                    var folder=Path.Combine(additions,"hazards");
                    Directory.CreateDirectory(folder);
                    string file=Path.Combine(folder,$"{target:X4}-{id:X4}.yaml");
                    var evidence=$"{result.At:O} ECU={target:X4} TX=22{id:X4} RX={(result.Raw.Length==0?"no-response":result.Raw)} alive={module} gateway={gateway}";
                    File.WriteAllText(file+".tmp",JsonSerializer.Serialize(new[]{new {
                        id=$"local-{target:X4}-{id:X4}",source="observation",status="experimental",
                        module=target.ToString("X4"),did=id.ToString("X4"),action="block",evidence }}));
                    File.Move(file+".tmp",file,true);
                    var outage=Stopwatch.StartNew();
                    while (outage.Elapsed.TotalSeconds<120 && !Moving && !token.IsCancellationRequested)
                    {
                        await Task.Delay(1000,token);
                        if (!await Alive(Gateway)) continue;
                        await Check();
                        if (!await Alive(target)) continue;
                        result=result with {Recovery=(DateTime.UtcNow-result.At).TotalSeconds};
                        break;
                    }
                    Add(result with {State="unsafe"});
                    return;
                }
            }
            if (state=="responded" && !noScaling.Contains(target))
            {
                var scale=await Send(target,ReadRequest.Scaling(id));
                if (scale?.Bytes is [0x64,_,_,..] b) result=result with {Scaling=Convert.ToHexString(b[3..])};
                if (scale?.Bytes is [0x7f,0x24,0x11 or 0x7f]) noScaling.Add(target);
            }
            Add(result);
        }
    }
}
