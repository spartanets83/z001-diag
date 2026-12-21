using System.Diagnostics;
using Z001Diag.Protocols;
using static Z001Diag.Protocols.ReadRequest;

namespace Z001Diag.Core;

// Lifetime is one connection session, including transparent reconnects.
public sealed class FaultReader(Catalog data,IDiagChannel channel,bool demo=false)
{
    private readonly DtcDecoder decoder=new(data,demo);
    private readonly Dictionary<(string,byte),byte> denied=[];
    private readonly Stopwatch safety=Stopwatch.StartNew();
    public Action<FaultResponse>? Response { get; set; }
    public Action<CheckedModule>? Saved { get; set; }
    public Action<ProgressInfo>? Progress { get; set; }

    private async Task<byte[]?> Ask(string address,ReadRequest request,List<string> issues,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte sub=request.Uds[1];
        if (denied.TryGetValue((address,sub),out byte previous))
        {
            issues.Add($"{sub:X2} NRC {previous:X2}");
            return null;
        }
        if (channel is Connection link)
        {
            if (safety.Elapsed.TotalSeconds>=5)
            {
                await link.Refresh(token);
                safety.Restart();
            }
            await link.EnsureStationary(token);
        }
        var result=await channel.ReadAsync(Connection.Hex(address),request,token);
        var reply=result.FirstOrDefault();
        var raw=reply?.Bytes??[];
        byte? nrc=raw is [0x7f,0x19,var value] ? value:null;
        if (nrc is 0x11 or 0x12 || (nrc == 0x31 && sub is 0x0a or 0x15)) denied[(address,sub)]=nrc.Value;
        string? issue=reply==null?"no-response":reply.Nack!=null?$"NACK {reply.Nack:X2}":
            nrc!=null?$"NRC {nrc:X2}":raw.Length<2 || raw[0]!=0x59 || raw[1]!=sub?"invalid":null;
        Response?.Invoke(new(address,Convert.ToHexString(request.Uds),DateTime.UtcNow,raw,reply?.Nack,nrc,issue));
        if (issue==null) return raw;
        issues.Add($"{sub:X2} {issue}");
        return null;
    }

    private async Task<(byte? Mask,DtcEntry[] Rows)> List(string address,ReadRequest request,List<string> issues,CancellationToken token)
    {
        var raw=await Ask(address,request,issues,token);
        if (raw!=null)
        {
            try { return (raw.Length>2?raw[2]:(byte)0,DtcResponse.Entries(raw,request.Uds[1])); }
            catch (InvalidDataException) { issues.Add($"{request.Uds[1]:X2} invalid"); }
        }
        return (null,[]);
    }

    public async Task Scan(FaultCheck check,IEnumerable<Module> search,CancellationToken token)
    {
        var profile=data.Get("vehicles",check.Profile);
        byte mask=Convert.ToByte((string?)profile["dtc_mask"]??"FF",16);
        var modules=search.ToArray();
        if (mask==0) throw new InvalidDataException("Empty DTC status mask");
        var elapsed=Stopwatch.StartNew();
        try
        {
            foreach (var m in modules)
            {
                token.ThrowIfCancellationRequested();
                var row=data.Find("modules",m.Name);
                var result=new CheckedModule(m.Address,m.Name,(string?)row?["domain"]??"unknown",
                    m.Responded?"skipped":m.Status,mask);
                // З7-4: a responder outside the catalogue is asked too; a catalogue module unless marked dtc: false.
                if (m.Responded && (row==null ? m.Name==m.Address : (bool?)row["dtc"]==true && (string?)row["address"]==m.Address))
                {
                    List<string> errors=[];
                    var current=await List(m.Address,DtcList(mask),errors,token);
                    var supported=await List(m.Address,DtcInformation(DtcReport.Supported),errors,token);
                    var permanent=await List(m.Address,DtcInformation(DtcReport.Permanent),errors,token);
                    if (Mirror(permanent.Rows,supported.Rows))
                    {
                        // З7-3: some modules answer 0x19 0x15 with their whole supported list (CEM on 001 2024).
                        errors.Add("15 mirror");
                        permanent=(null,[]);
                        denied[(m.Address,0x15)]=0x31;
                    }
                    bool Ok(byte sub,byte? bits)=>bits!=null || denied.ContainsKey((m.Address,sub));
                    // Stage 7: 0x1692 and 0x1693 refuse service 0x19 with NRC 0x11 — they have no fault memory to read.
                    bool unsupported=current.Mask==null && denied.GetValueOrDefault((m.Address,(byte)2))==0x11;
                    result=result with
                    {
                        State=unsupported ? "unsupported" :
                            current.Mask!=null && Ok(10,supported.Mask) && Ok(21,permanent.Mask) ? "ok" : string.Join(", ",errors),
                        Available=current.Mask, PermanentMask=permanent.Mask, SupportedMask=supported.Mask,
                        Supported=supported.Rows.Select(x=>x.Code).Distinct().ToArray()
                    };
                    var found=current.Rows.DistinctBy(x=>x.Code).ToDictionary(x=>x.Code);
                    var fixedCodes=permanent.Rows.DistinctBy(x=>x.Code).ToDictionary(x=>x.Code);
                    foreach (string code in found.Keys.Union(fixedCodes.Keys))
                    {
                        var stored=found.GetValueOrDefault(code);
                        var permanentEntry=fixedCodes.GetValueOrDefault(code);
                        byte status=(stored??permanentEntry!).Value;
                        byte available=(stored==null?permanent.Mask:current.Mask)!.Value;
                        check.Codes.Add(new(m.Address,m.Name,code,status,available,permanentEntry?.Value,permanent.Mask,
                            decoder.Categories(status,available,permanentEntry!=null)));
                    }
                }
                check.Modules.Add(result);
                Saved?.Invoke(result);
                int done=check.Modules.Count;
                Progress?.Invoke(new(done,modules.Length,(int)Math.Ceiling(elapsed.Elapsed.TotalSeconds*(modules.Length-done)/done)));
            }
            check.State=check.Modules.All(m=>m.Complete || m.State is "skipped" or "not-equipped" or "no-response" or "unsupported")
                ? "complete":"partial";
        }
        catch { check.State="partial"; throw; }
    }

    public static bool Mirror(DtcEntry[] permanent,DtcEntry[] supported)=>
        permanent.Length>0 && supported.Length>1 && permanent.Select(e=>e.Code).ToHashSet().SetEquals(supported.Select(e=>e.Code));

    public async Task<FaultDetails> Details(string address,string hex,CancellationToken token)
    {
        List<string> issues=[];
        var ids=await List(address,DtcInformation(DtcReport.SnapshotIdentifiers),issues,token);
        var (snapshots,extended)=await Records(address,hex,ids.Rows,issues,token);
        var counters=await List(address,DtcInformation(DtcReport.Counters),issues,token);
        return new(address,hex,snapshots,extended,counters.Rows.FirstOrDefault(x=>x.Code==hex)?.Value,issues.ToArray());
    }

    private async Task<(List<DtcPart> Snapshots,List<DtcPart> Extended)> Records(string address,string hex,DtcEntry[] ids,
        List<string> issues,CancellationToken token)
    {
        List<DtcPart> snapshots=[],extended=[];
        uint code=Convert.ToUInt32(hex,16);
        async Task Record(byte number,bool ext,List<DtcPart> target)
        {
            var request=DtcRecord(code,number,ext);
            var bytes=await Ask(address,request,issues,token);
            if (bytes==null) return;
            try { target.AddRange(decoder.Details(address,request,bytes)); }
            catch (InvalidDataException) { issues.Add($"{request.Uds[1]:X2} invalid"); }
        }
        byte[] numbers=ids.Where(e=>e.Code==hex).Select(e=>e.Value).Distinct().ToArray();
        if (numbers.Length==0) numbers=[255];
        foreach (byte number in numbers) await Record(number,false,snapshots);
        await Record(255,true,extended);
        return (snapshots,extended);
    }

    // rc.9: the snapshot (odometer, clock, 12 V at the failure) and counters of every fault and history code in one
    // pass after a full check. The module-wide lists (19 03, 19 14) are read once per module; the module's own clock
    // DD00 and odometer DD01 are read with them, so the age of each code can be told. Service 0x19 and 0x22 only.
    public async Task Snapshots(FaultCheck check,Action<FaultDetails>? saved,CancellationToken token)
    {
        var groups=check.Codes.Where(c=>c.IsFault || c.IsHistory).GroupBy(c=>c.Address).ToList();
        int total=groups.Sum(g=>g.Count()),done=0;
        var elapsed=Stopwatch.StartNew();
        foreach (var module in groups)
        {
            List<string> shared=[];
            var ids=await List(module.Key,DtcInformation(DtcReport.SnapshotIdentifiers),shared,token);
            var counters=await List(module.Key,DtcInformation(DtcReport.Counters),shared,token);
            var (clock,odometer)=await Now(module.Key,token);
            foreach (var fault in module)
            {
                List<string> issues=[..shared];
                var (snapshots,extended)=await Records(module.Key,fault.Code,ids.Rows,issues,token);
                var detail=new FaultDetails(module.Key,fault.Code,snapshots,extended,
                    counters.Rows.FirstOrDefault(x=>x.Code==fault.Code)?.Value,issues.ToArray())
                    { ClockNow=clock, OdometerNow=odometer };
                check.Details.RemoveAll(d=>d.Address==detail.Address && d.Code==detail.Code);
                check.Details.Add(detail);
                saved?.Invoke(detail);
                done++;
                Progress?.Invoke(new(done,total,(int)Math.Ceiling(elapsed.Elapsed.TotalSeconds*(total-done)/done)));
            }
        }
    }

    private async Task<(string? Clock,string? Odometer)> Now(string address,CancellationToken token)
    {
        async Task<string?> Value(ushort did,int length)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var reply=(await channel.ReadAsync(Connection.Hex(address),Identifiers(did),token)).FirstOrDefault();
                var raw=reply?.Bytes??[];
                return raw.Length==3+length && raw[0]==0x62 && raw[1]==(byte)(did>>8) && raw[2]==(byte)did
                    ? Convert.ToHexString(raw.AsSpan(3)) : null;
            }
            catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException) { return null; }
        }
        return (await Value(0xDD00,4),await Value(0xDD01,3));
    }
}
