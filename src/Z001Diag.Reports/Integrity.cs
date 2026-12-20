using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public record DistanceSource(string Address,string Did,decimal Km,DateTime ReadAt,string Confidence,
    string? Code=null,byte? Record=null,int? CheckId=null,DateTime? EventAt=null)
{
    public string Unit=>"km";
    public TimeSpan? SnapshotAge(DateTime asOf)=>asOf-EventAt;
}

public record DistanceGap(DistanceSource Left,DistanceSource Right,decimal Km,decimal Percent);
public record IntegrityIssue(string Reason,string? Address=null,int? CheckId=null);
public record RestraintField(Field Field,bool RawOnly);
public record RestraintCode(int CheckId,Fault Fault,Description Description);
public record Restraints(string Address,List<RestraintField> Fields,List<RestraintCode> Codes,
    List<StoredResponse> Responses);

public record Integrity(List<DistanceSource> Sources,List<DistanceGap> Gaps,
    List<IntegrityIssue> Issues,Restraints Srs)
{
    public static Integrity Read(Session session,Catalog data,bool russian)
    {
        var header=session.Header();
        var passport=session.Passport<Passport>();
        var rules=data.Get("identity","sea");
        var signals=rules["mileage_signals"]!.AsArray().Select(id=>data.Get("signals",id!.ToString()))
            .ToDictionary(row=>row["did"]!.ToString());
        var srs=new Restraints(data.Get("modules","SRS")["address"]!.ToString(),[],[],[]);
        var book=new DtcBook(data);
        List<IntegrityIssue> issues=[];
        List<DistanceSource> sources=[];
        if(passport!=null)
        {
            if(passport.Profile!=header.Profile || passport.Reasons.Contains("conflict"))issues.Add(new("profile"));
            if(passport.Vin!=header.Vin)issues.Add(new("vin"));
        }
        foreach(var module in session.Modules<Module>())
        {
            if(module.Foreign)issues.Add(new("foreign",module.Address));
            if(module.Status is "unknown" or "no-response")issues.Add(new(module.Status,module.Address));
        }

        decimal? Distance(string address,string did,string raw,string? unit)
        {
            if(unit?.Trim()!="km" || !signals.TryGetValue(did,out var signal) ||
                signal["unit"]?.ToString().Trim()!="km" || raw.Length!=2*(int?)signal["len"] ||
                !raw.All(Uri.IsHexDigit))return null;
            return Decoder.Decode(Decoder.ForModule(signal,address),Convert.FromHexString(raw)) is { Status:ReadingStatus.Value, Value:decimal km } && km>=0?km:null;
        }

        foreach(var field in session.Readings<Field>())
        {
            if(field.Missing || field.Nrc!=null || field.Nack!=null || field.AmbiguousNrc!=null ||
                field.Raw.Length==0 || field.Did.Length!=4 || !field.Did.All(Uri.IsHexDigit))continue;
            if(field.Did==rules["vin"]!.ToString() && field.Raw.Length==34 && header.Vin.Length==17 &&
                field.Value!=header.Vin && PartNumbers.Written(field.Raw) && !issues.Contains(new("foreign",field.Address)))
                issues.Add(new("foreign",field.Address));
            var km=Distance(field.Address,field.Did,field.Raw,field.Unit);
            if(km!=null)sources.Add(new(field.Address,field.Did,km.Value,field.At,field.Confidence));
            if(field.Address==srs.Address && data.Find("dids",field.Did)!=null &&
                !data.Hazards.Any(h=>h.Target==Connection.Hex(field.Address) && h.Did==Connection.Hex(field.Did)))
                srs.Fields.Add(new(field,km==null && field.Raw==field.Value));
        }
        foreach(var check in session.Checks<FaultCheck>().Select(c=>c.DropMirroredPermanent()))
        {
            if(check.Vin!=header.Vin || check.Profile!=header.Profile)
            {
                issues.Add(new(check.Vin!=header.Vin?"vin":"profile",CheckId:check.Id));
                continue;
            }
            foreach(var fault in check.Codes.Where(f=>f.Address==srs.Address))
                srs.Codes.Add(new(check.Id,fault,book.Describe(fault.Code,russian,fault.Module,check.Profile)));
            srs.Responses.AddRange(session.Responses(check.Id,srs.Address)
                .Where(r=>r.Request.StartsWith("19",StringComparison.Ordinal)));
            var details=session.Details<FaultDetails>(check.Id).Concat(check.Details)
                .DistinctBy(d=>(d.Address,d.Code));
            foreach(var detail in details)
            {
                foreach(var part in detail.Snapshots)
                {
                    if(part.Provisional || part.Problem!=null || part.Did is not {} did ||
                        Distance(detail.Address,did,part.Raw,part.Unit) is not {} km)continue;
                    var format=data.Find("formats",detail.Address+"-"+did)??data.Find("formats",did);
                    if(format?["signal"]?.ToString()!=signals[did]["id"]!.ToString())continue;
                    var response=session.Responses(check.Id,detail.Address).LastOrDefault(r=>
                        r.Request.StartsWith("1904"+detail.Code,StringComparison.Ordinal) && r.Issue==null);
                    sources.Add(new(detail.Address,did,km,response?.At??detail.SnapshotReadAt??check.At,
                        format!["status"]!.ToString(),detail.Code,part.Record,check.Id));
                }
            }
        }

        var gaps=new List<DistanceGap>();
        decimal threshold=(decimal)rules["mileage_gap_km"]!,percent=(decimal)rules["mileage_gap_percent"]!;
        for(int i=0;i<sources.Count;i++)
        for(int j=i+1;j<sources.Count;j++)
        {
            var a=sources[i];
            var b=sources[j];
            decimal delta=Math.Abs(a.Km-b.Km),maximum=Math.Max(a.Km,b.Km);
            if(delta>threshold && delta*100>percent*maximum)
                gaps.Add(new(a,b,delta,delta*100/maximum));
        }
        return new(sources,gaps,issues,srs);
    }
}
