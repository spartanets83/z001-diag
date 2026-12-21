using System.Net;
using System.Text;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public record ReplayedInspection(Passport Passport,List<Module> Modules,List<Field> Fields,
    FaultCheck Check,BatterySnapshot Battery,Assessment Assessment);

public static class InspectionReplay
{
    private sealed class Recorded(TraceFile trace,Catalog data):IDiagChannel
    {
        private readonly ReplayChannel channel=new(trace);
        public bool CanProbe(ushort target)=>channel.CanProbe(target);
        private readonly Queue<DoipFrame> requests=new(trace.Records.Where(r=>(string?)r["dir"]=="tx" &&
            (string?)r["doip"]=="0x8001").Select(r=>DoipFrame.Decode(Convert.FromHexString((string)r["wire"]!))));
        private readonly HashSet<(ushort,ushort)> safety=new[]{"vddm_speed","power_mode","supply_v_dd02",
            "low_volt_rail","charge_state","park"}.Select(id=>data.Find("signals",id)).Where(s=>s!=null)
            .SelectMany(s=>Targets(data,Connection.Hex(s!["modules"]![0]!.ToString())).Select(t=>(t,Connection.Hex(s["did"]!.ToString())))).ToHashSet();

        // A silent module's signals may have been read at its alternate address (BECM 0x1635 → BMU 0x1695).
        private static IEnumerable<ushort> Targets(Catalog data,ushort target)
        {
            yield return target;
            if(data.Rows("modules").FirstOrDefault(m=>(string?)m["address"] is {} a && Connection.Hex(a)==target)?["alternate"] is {} other)
                yield return Connection.Hex(other.ToString());
        }

        // Presence as the live connection learnt it: TesterPresent answers and any answer of a module.
        private readonly Dictionary<ushort,bool> presence=[];
        public bool? Present(ushort address)=>presence.TryGetValue(address,out bool seen)?seen:null;
        private async Task<IReadOnlyList<DiagReply>> Play(ushort target,ReadRequest request,CancellationToken token)
        {
            var replies=await channel.ReadAsync(target,request,token);
            if(target==ReadOnlyGuard.Functional)
            {
                if(request.Uds is [0x3e,..])foreach(var r in replies.Where(r=>r.Bytes is [0x7e,..]))presence[r.Source]=true;
            }
            else if(replies.Any(r=>r.Source==target && r.Bytes.Length>0))presence[target]=true;
            else if(request.Uds is [0x3e,..])presence.TryAdd(target,false);
            return replies;
        }

        public async Task<(string Vin,ushort Gateway)> Start(CancellationToken token)
        {
            string did=data.Get("identity","sea")["vin"]!.ToString();
            string vin="";
            ushort gateway=0;
            foreach(var row in trace.Records.Where(r=>(string?)r["doip"]=="0x0004" && (string?)r["dir"]=="rx").Take(1))
            {
                var frame=DoipFrame.Decode(Convert.FromHexString((string)row["wire"]!));
                if(frame.Payload.Length<19)throw new InvalidDataException();
                vin=Encoding.ASCII.GetString(frame.Payload[..17]);
                gateway=System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(frame.Payload[17..]);
            }
            while(requests.TryPeek(out var frame) && !(frame.Target==ReadOnlyGuard.Functional && frame.Uds is [0x3e,0]))
            {
                requests.Dequeue();
                var replies=await Play(frame.Target,ReadRequest.FromTrace(frame.Uds),token);
                if(frame.Uds.SequenceEqual(ReadRequest.Identifiers(Connection.Hex(did)).Uds) &&
                    replies.FirstOrDefault()?.Bytes is [0x62,_,_,..] raw && raw.Length==20)
                {
                    gateway=frame.Target;
                    vin=Encoding.ASCII.GetString(raw,3,17);
                }
            }
            if(gateway==0 || requests.Count==0)throw new InvalidDataException("No full inspection.");
            return (vin,gateway);
        }

        public bool Grouped=>requests.TakeWhile(f=>f.Uds[0]!=0x19).Any(f=>f.Uds[0]==0x22 && f.Uds.Length>3);
        // rc.9: a full check reads the snapshots of its real codes, module by module: 19 03 and right after it 19 14.
        // A single "details" request reads 19 14 last, after the records.
        public bool SnapshotPass=>requests.Zip(requests.Skip(1)).Any(p=>p.First.Uds is [0x19,3] && p.Second.Uds is [0x19,0x14] &&
            p.First.Target==p.Second.Target);
        private bool Safety(DoipFrame f)=>f.Uds is [0x22,var hi,var lo] && safety.Contains((f.Target,(ushort)(hi<<8|lo)));
        public async Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target,ReadRequest request,CancellationToken token)
        {
            while(requests.TryDequeue(out var frame))
            {
                if(frame.Target==target && frame.Uds.SequenceEqual(request.Uds))
                    return await Play(target,request,token);
                if(!Safety(frame))throw new InvalidDataException($"Unexpected {frame.Target:X4}/{Convert.ToHexString(frame.Uds)}");
                await Play(frame.Target,ReadRequest.FromTrace(frame.Uds),token);
            }
            throw new EndOfStreamException();
        }

        public async Task Details(FaultReader reader,FaultCheck check,CancellationToken token)
        {
            while(requests.TryPeek(out var frame))
            {
                if(Safety(frame))
                {
                    requests.Dequeue();
                    await Play(frame.Target,ReadRequest.FromTrace(frame.Uds),token);
                    continue;
                }
                if(frame.Uds is not [0x19,3])break;
                var record=requests.Skip(1).FirstOrDefault(f=>f.Target==frame.Target && f.Uds is [0x19,4 or 6,_,_,_,_]);
                if(record==null)break;
                var code=Convert.ToHexString(record.Uds[2..5]);
                var detail=await reader.Details($"0x{frame.Target:X4}",code,token);
                check.Details.RemoveAll(d=>d.Address==detail.Address && d.Code==detail.Code);
                check.Details.Add(detail);
            }
        }
    }

    public static async Task<ReplayedInspection> Run(TraceFile trace,Catalog data,string? manual=null,CancellationToken token=default)
    {
        if((string?)trace.Header["disclosure"] is "Anonymous" or "Masked" ||
            trace.Audit(data.Hazards,data.DriveSafe).Count!=0)throw new InvalidDataException("Full audited trace required.");
        var recorded=new Recorded(trace,data);
        var (vin,gateway)=await recorded.Start(token);
        bool demo=(bool?)trace.Header["demo"]==true;
        var reader=new FaultReader(data,recorded,demo || IPAddress.IsLoopback(IPAddress.Parse((string)trace.Header["adapter"]!)));
        var scan=new Inspection(data,recorded,vin,gateway,manual){Reader=reader,ProbeGroups=recorded.Grouped,ReadSnapshots=recorded.SnapshotPass};
        var passport=await scan.Run(true,token);
        var shot=await new BatteryReader(data,recorded,presence:recorded.Present).Capture(token,demo);
        await recorded.Details(reader,scan.Check!,token);
        var assessment=Assessment.Evaluate(data,shot,passport.Chemistry??(demo?"NCM":null));
        return new(passport,scan.Modules,scan.Fields,scan.Check!,shot,assessment);
    }
}
