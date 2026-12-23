using System.Globalization;
using System.Text.Json;
using Z001Diag.Core;

namespace Z001Diag.Reports;

public sealed partial class Report
{
    private static readonly Dictionary<string,string[]> Words=JsonSerializer.Deserialize<Dictionary<string,string[]>>(
        typeof(Report).Assembly.GetManifestResourceStream("Z001Diag.Reports.ReportText.json")!)!;
    private readonly bool russian;
    private readonly CultureInfo culture;
    private readonly List<Section> sections=[];
    private sealed record Section(string Name,List<Line> Lines);
    private sealed record Line(string Label,string Content,bool Warning=false);
    private string T(string key)=>Words.TryGetValue(key,out var pair)?pair[russian?0:1]:key;
    private string Unit(string? symbol)=>Units.Format(symbol,russian);
    private string N(decimal? value)=>value?.ToString("0.###",culture)??"—";
    private string AgeText(FaultAge? age)
    {
        if(age is not { Known:true })return "";
        List<string> parts=[];
        if(age.DaysAgo is double days)parts.Add(days<1?T("ageToday"):string.Format(T("ageDays"),Math.Round(days)));
        if(age.KmAgo is decimal km)parts.Add(string.Format(T("ageKm"),Math.Round(km)));
        if(age.LastKm is decimal at)parts.Add(string.Format(T("ageAtKm"),Math.Round(at)));
        if(age.Volts is decimal volts)parts.Add($"12 {Unit("V")} {volts.ToString("0.0#",culture)}");
        if(age.Detection is byte count)parts.Add($"{T("counter")} {count}");
        return string.Join("   ·   ",parts);
    }
    private readonly string subtitle;
    private readonly string titleKey="title";

    public Report(SessionData data,Catalog catalog,bool russian)
    {
        this.russian=russian;
        culture=CultureInfo.GetCultureInfo(russian?"ru-RU":"en-US");
        string Date(DateTime at)=>data.Level==Disclosure.Anonymous?
            (at-DateTime.UnixEpoch).ToString("c",culture):at.ToLocalTime().ToString("g",culture);
        void Start(string key)=>sections.Add(new(T(key),[]));
        void Add(string label,string? content,bool warning=false)=>
            sections[^1].Lines.Add(new(label,string.IsNullOrWhiteSpace(content)?T("none"):content,warning));
        var h=data.Header;
        var p=data.Passport;
        var book=new DtcBook(catalog);
        var integrity=data.Integrity;
        subtitle=string.Join("   /   ",new[]{T(data.Level.ToString()),Date(h.Started),h.Demo?T("demo"):null,h.Imported?T("imported"):null}
            .Where(x=>x!=null));
        Start("passport");
        if(p?.Complete!=true || h.State!="complete" || data.Checks.Any(c=>c.State!="complete"))
            Add(T("status"),T("partial"),true);
        if(h.Vin.Length>0)Add("VIN",h.Vin);
        Add(T("model"),$"{p?.Model}   {p?.Year}   {p?.Drive}   ·   {h.Profile}");
        if(p!=null)
        {
            Add(T("battery"),$"{p.Chemistry}   {p.Capacity} {Unit("kWh")}   {p.Voltage} {Unit("V")}   ·   {T("groups")} {p.Groups}");
            Add("SW",p.Software);
            Add(T("distance"),p.Odometer==null?null:p.Odometer+" "+Unit("km"));
            Add(T("blocks"),$"{p.Blocks}   ·   {T("faults")} {data.Checks.MaxBy(c=>c.At)?.Faults ?? p.Errors}");
        }
        Start("integrity");
        foreach(var issue in integrity.Issues)Add(issue.Address??T("warning"),T(issue.Reason),true);
        string Source(DistanceSource s)=>$"{s.Address} / {s.Did}"+(s.Code==null?"":$" / {s.Code} #{s.Record}");
        foreach(var gap in integrity.Gaps)
            Add(T("gap"),$"{Source(gap.Left)} ↔ {Source(gap.Right)}   ·   {N(gap.Km)} {Unit("km")}   ({N(gap.Percent)} %)",true);
        Start("distance");
        foreach(var s in integrity.Sources)
            Add(Source(s),$"{N(s.Km)} {Unit("km")}   ·   {T("read")} {Date(s.ReadAt)}   ·   {s.Confidence}"+
                (s.Code==null?"":"   ·   "+T("age")));
        if(integrity.Sources.Any(s=>s.Code!=null))Add("DTC",T("hint"));

        Start("blocks");
        var software=catalog.Get("identity","sea")["software"]!.AsArray().Select(x=>x!.ToString()).ToHashSet();
        var fields=data.Fields.ToLookup(f=>f.Address);
        foreach(var module in data.Modules)
        {
            var versions=fields[module.Address].Where(f=>software.Contains(f.Did) && f.Raw.Length+f.Value.Length>0 &&
                !f.Missing && f.Nrc==null && f.Nack==null).Select(f=>f.Did+" "+f.Value).Distinct();
            Add(module.Address+"   "+ModuleNames.Title(catalog,module.Name,module.Address,russian),string.Join("   ·   ",versions.Prepend(T(module.Status))),module.Foreign);
        }
        Start("dtc");
        foreach(var check in data.Checks)
        {
            // З7-3: faults and history are listed; codes whose tests have not run are only counted per module.
            Add(Date(check.At),$"{T("faults")} {check.Faults}   ·   {T("active")} {check.Count("active")}   ·   {T("historyOnly")} {check.HistoryOnly}   ·   {T("untested")} {check.NotTested}");
            // rc.10: a list of codes right after clearing says nothing about the car, so the report names what was cleared.
            foreach(var clear in check.Clears??[])
                Add($"{T("cleared")}   {clear.Module} {clear.Address}   {Date(clear.At)}",ClearText(clear),clear.State!="cleared");
            if(check.Clears?.Any(c=>c.Sent)==true)Add(T("cleared"),T("clearedNote"),true);
            var untested=check.Codes.Where(c=>c.NotTested).GroupBy(c=>c.Module).Select(g=>g.Key+" "+g.Count()).ToList();
            if(untested.Count>0)Add(T("untested"),string.Join("   ",untested));
            foreach(var fault in check.Codes.Where(c=>!c.NotTested))
            {
                var d=book.Describe(fault.Code,russian,fault.Module,check.Profile);
                Add(fault.Module+"   "+fault.Sae,$"{fault.Address}   ·   0x{fault.Status:X2}   {d.Text??d.Original??T("raw")}   {d.Failure}   {d.Confidence}"+
                    (d.ManualReview==false?"   ·   "+T("unchecked"):"")+(d.Note!=null?"\n"+d.Note:""));
            }
            foreach(var detail in check.Details)
            {
                foreach(var part in detail.Snapshots.Concat(detail.Extended))
                    Add($"{detail.Address} / {detail.Code} #{part.Record}",$"{part.Did} {part.Name}   {part.Value??T("raw")} {Unit(part.Unit)}   {part.Raw}   {part.Problem}");
                foreach(string issue in detail.Issues)Add(detail.Code,issue,true);
            }
        }
        // rc.9: the diagnostic card of the latest check, who complains about whom, and the change since the check before.
        if(data.Checks.OrderBy(c=>c.At).ToList() is { Count: >0 } ordered)
        {
            var latest=ordered[^1];
            Start("triageTitle");
            var card=Triage.Card(catalog,latest,russian);
            foreach(var level in new[]{Urgency.Stop,Urgency.Plan,Urgency.Watch})
                Add(T("urgency"+level),card.Count(t=>t.Level==level).ToString(),level==Urgency.Stop && card.Any(t=>t.Level==level));
            foreach(var item in card)
            {
                var age=FaultAge.Of(catalog,latest.Details.Find(d=>d.Address==item.Fault.Address && d.Code==item.Fault.Code));
                Add($"{T("urgency"+item.Level)}   {item.Fault.Module} {item.Fault.Sae}",
                    $"{item.Meaning.Meaning}   ·   {T(item.Reason)}"+(item.Meaning.Note??(item.Hint==null?null:T(item.Hint))) switch
                    { null=>"", var hint=>"\n"+hint }+(AgeText(age) is { Length:>0 } text?"\n"+T("faultAge")+"   "+text:""),
                    item.Level==Urgency.Stop);
            }
            Start("complaints");
            foreach(var c in Topology.Of(catalog,latest,data.Modules))
                Add($"{c.Fault.Module} {c.Fault.Sae}",$"→ {c.TargetModule??c.Target}   {c.TargetAddress}   ·   "+
                    T(c.TargetResponded switch { true=>"targetOnline", false=>"targetSilent", _=>"targetUnknown" })+
                    (c.Ethernet?"   ·   Ethernet":""),c.TargetResponded==false);
            if(ordered.Count>=2)
            {
                Start("compareChecks");
                try
                {
                    var diff=FaultCheck.Compare(ordered[^2],latest);
                    Add(T("period"),$"{Date(ordered[^2].At)} → {Date(latest.At)}");
                    foreach(var (key,list) in new[]{("appeared",diff.Appeared),("disappeared",diff.Disappeared),("uncertain",diff.Uncertain)})
                        Add(T(key),list.Count==0?T("none"):string.Join(",   ",list.Select(f=>$"{f.Module} {f.Sae}")),key=="appeared" && list.Count>0);
                    Add(T("changedStatus"),diff.Changed.Count==0?T("none"):string.Join(",   ",
                        diff.Changed.Select(x=>$"{x.After.Module} {x.After.Sae} {x.Before.Status:X2}→{x.After.Status:X2}")));
                }
                catch(ArgumentException){Add(T("status"),T("compareUnavailable"));}
            }
        }
        Start("SRS");
        var srs=integrity.Srs;
        foreach(var code in srs.Codes)Add(code.Fault.Sae,code.Description.Text??code.Description.Original??T("raw"));
        foreach(var field in srs.Fields)
            Add(srs.Address+" / "+field.Field.Did,field.RawOnly?T("raw")+"   "+field.Field.Raw:field.Field.Value);
        foreach(var response in srs.Responses.Where(r=>r.Raw.Length>0 || r.Issue!=null))
            Add(srs.Address+" / "+response.Request,$"{T("raw")}   {Convert.ToHexString(response.Raw)}   {response.Issue}");

        Start("battery");
        if(data.Battery is {} energy)
        {
            var shot=energy.Snapshot;
            if(energy.Partial)Add(T("status"),T("partial"),true);
            Add(Date(shot.At),$"{energy.Chemistry}   ·   {T(energy.Assessment.Overall.ToString())}");
            foreach(var item in energy.Assessment.Ratings)
                Add(T(item.Key),$"{N(item.Value)} {Unit(item.Unit)}   ·   {T(item.Level.ToString())}   {item.Context}",item.Level is Grade.Poor or Grade.Attention);
            foreach(var item in shot.Fields.Values.Where(v=>v.Array==null))
                Add(catalog.Find("signals",item.Id)?[russian?"name_ru":"name_en"]?.ToString()??item.Id,$"{item.Text??N(item.Number)} {Unit(item.Unit)}   ·   {item.Did}   {T(item.Status)}");
            Start("cells");
            if(shot.Range is {} range)
                Add(T("spread"),$"{N(range.Spread*1000)} {Unit("mV")}   ·   min #{range.Lowest}   {N(range.Min)} {Unit("V")}   ·   max #{range.Highest}   {N(range.Max)} {Unit("V")}");
            int index=0;
            foreach(var row in (shot.Cells??[]).Chunk(6))
            {
                int first=index+1;
                var values=row.Select(v=>$"#{++index}  {N(v)}");
                Add($"{first}–{first+row.Length-1}",string.Join("     ",values),
                    energy.Assessment.Outliers.Any(i=>i>=first && i<first+row.Length));
            }
            Start("history");
            foreach(var w in data.History)
                Add(Date(w.At),$"SOH {N(w.Health)} %   ·   {N(w.Estimate)} %   ·   {N(w.CapacityAh)} {Unit("Ah")}   ·   {N(w.EnergyKwh)} {Unit("kWh")}   ·   {N(w.SpreadMv)} {Unit("mV")}   ·   {N(w.SupplyV)} {Unit("V")}");
        }
        Start("supply");
        if(data.Battery is {} battery)
        {
            Add("12 "+Unit("V"),N(battery.Snapshot.Number("supply_v_dd02")??battery.Snapshot.Number("low_volt_rail"))+" "+Unit("V"));
            if(battery.Charge is {} charge)
            {
                Add("ΔSOC BMS",$"{N(charge.Delta)} %   ·   {N(charge.EnergyKwh)} {Unit("kWh")}");
                if(charge.Inconsistent)Add("SOH",T("invalid"),true);
                else if(charge.Health!=null)
                {
                    Add("SOH",$"{N(charge.Health)} %   ·   {T("interval")} [{N(charge.Lower)}–{N(charge.Upper)}] %");
                    if(charge.Estimate is {} e)Add(e.Chemistry,$"{T("estimated")}   {N(e.MinV)}–{N(e.MaxV)} {Unit("V")}   ·   {e.Source}",true);
                }
                else Add("SOH",charge.Reason??T("none"));
                Add(T("counter"),N(charge.CounterAh)+" "+Unit("Ah"));
                Add(T("integral"),N(charge.IntegratedAh)+" "+Unit("Ah"));
                foreach(var pause in charge.Pauses)Add(T("pause"),$"{Date(pause.At)}   {N(pause.Seconds)} {Unit("s")}   ·   {T(pause.Cause)}");
            }
        }
        if(data.Media is {} media)
        {
            Start("media");
            foreach(var item in media.Values)
                Add(item.Key+" / "+item.Area,$"{N(item.Value)} {Unit(item.Unit)}   {item.Reason}   ·   {item.Source}");
            foreach(var entry in media.Report.Fields)Add(entry.Key,entry.Value??entry.Reason);
            if(media.Report.Events.Length>0 || media.Values.Any(v=>v.Diagnostics?.Length>0))
            {
                Start("logs");
                foreach(var entry in media.Report.Events)Add(Date(entry.At),entry.Value);
                foreach(var d in media.Values.SelectMany(v=>v.Diagnostics??[]))Add(d.Source,d.Text);
            }
        }
        Start("notes");
        Add("Z001 Diag",typeof(Report).Assembly.GetCustomAttributes(false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .Single().InformationalVersion.Split('+')[0]);
        Add(T("data"),$"SEA v{catalog.Get("identity","sea")["version"]}   ·   "+
            string.Join(", ",data.Fields.Select(f=>f.Confidence).Append(catalog.Get("identity","sea")["status"]!.ToString()).Distinct()));
        Add("Z001",T("note"));
        foreach(var section in sections.Where(s=>s.Lines.Count==0))section.Lines.Add(new("—",T("none")));
    }
}
