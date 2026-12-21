using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Core;

/// <summary>rc.9: how long ago a code failed, from the snapshot the module stored with it.</summary>
/// <param name="FirstKm">Odometer at the oldest stored snapshot.</param>
/// <param name="LastKm">Odometer at the newest stored snapshot.</param>
/// <param name="KmAgo">Kilometres driven since the newest snapshot.</param>
/// <param name="DaysAgo">Days since the newest snapshot by the car's clock DD00 (0.1 s, shared by all modules).</param>
/// <param name="Volts">12 V supply at the newest snapshot.</param>
public sealed record FaultAge(decimal? FirstKm,decimal? LastKm,decimal? KmAgo,double? DaysAgo,decimal? Volts,byte? Detection)
{
    public bool Known=>LastKm!=null || DaysAgo!=null;

    public static FaultAge? Of(Catalog data,FaultDetails? detail)
    {
        if (detail==null) return null;
        // TCAM 0x1011 keeps its odometer little-endian (signals.yaml, odometer overrides).
        bool little=(string?)data.Find("signals","odometer")?["overrides"]?[detail.Address[2..]]?["endian"]=="LE";
        decimal? Km(string raw)
        {
            if (raw.Length!=6) return null;
            var bytes=Convert.FromHexString(raw);
            if (little) Array.Reverse(bytes);
            uint value=(uint)(bytes[0]<<16|bytes[1]<<8|bytes[2]);
            return value==0xFFFFFF ? null : value;
        }
        static uint? Clock(string? raw)=>raw is { Length:8 } && uint.TryParse(raw,NumberStyles.HexNumber,null,out uint v) &&
            v is not (0 or uint.MaxValue) ? v : null;
        var records=detail.Snapshots.GroupBy(p=>p.Record).Select(g=>(
            Km: g.Where(p=>p.Did=="DD01").Select(p=>Km(p.Raw)).FirstOrDefault(),
            Clock: g.Where(p=>p.Did=="DD00").Select(p=>Clock(p.Raw)).FirstOrDefault(),
            Volts: g.Where(p=>p.Did=="DD02" && p.Problem==null && p.Value!=null)
                .Select(p=>decimal.TryParse(p.Value,NumberStyles.Number,CultureInfo.InvariantCulture,out var v)?v:(decimal?)null)
                .FirstOrDefault())).ToList();
        var kms=records.Where(r=>r.Km!=null).Select(r=>r.Km!.Value).ToList();
        var withClock=records.Where(r=>r.Clock!=null).ToList();
        var withKm=records.Where(r=>r.Km!=null).ToList();
        var newest=withClock.Count>0 ? withClock.MaxBy(r=>r.Clock) : withKm.Count>0 ? withKm.MaxBy(r=>r.Km) :
            records.Count>0 ? records[^1] : default;
        decimal? now=detail.OdometerNow is { } o ? Km(o) : null;
        uint? clockNow=Clock(detail.ClockNow);
        decimal? last=kms.Count>0 ? kms.Max() : null;
        double? days=newest.Clock is uint at && clockNow is uint current && current>=at ? (current-at)*0.1/86400 : null;
        decimal? ago=now!=null && last!=null && now>=last ? now-last : null;
        if (kms.Count==0 && days==null && newest.Volts==null && detail.Detection==null) return null;
        return new(kms.Count>0 ? kms.Min() : null,last,ago,days,newest.Volts,detail.Detection);
    }
}

public enum Urgency { Stop, Plan, Watch }

/// <summary>rc.9: one line of the diagnostic card: how urgent a code is, why, and what to check first.</summary>
/// <param name="Reason">Text key: triageLamp, triageCritical, triageActive, triageCalibration, triageStoredCritical, triageEvent, triageStored, triageHistory.</param>
/// <param name="Hint">Text key of the generic advice (hint*), when the code has no own note.</param>
public sealed record TriageItem(Fault Fault,Urgency Level,string Reason,string? Hint,bool Calibration,Description Meaning);

public static class Triage
{
    // High voltage and charging, brakes, steering and the chassis computer, airbags: an active fault there is not driven on.
    private static readonly HashSet<string> Critical=["energy","chassis","safety"];

    /// <summary>Failure types that say a module needs programming, calibration or configuration (SAE J2012: 51, 54-57).</summary>
    public static bool NeedsSetup(Fault fault,string? english)=>Convert.ToByte(fault.Code[4..],16) is 0x51 or 0x54 or 0x55 or 0x56 or 0x57 ||
        Regex.IsMatch(english??"",@"\bcalibrat|\bnot configured\b",RegexOptions.IgnoreCase);

    public static TriageItem Of(Catalog data,DtcBook book,Fault fault,bool russian,string? profile)
    {
        var meaning=book.Describe(fault.Code,russian,fault.Module,profile);
        var english=russian ? book.Describe(fault.Code,false,fault.Module,profile) : meaning;
        string domain=(string?)data.Find("modules",fault.Module)?["domain"]??"unknown";
        byte ftb=Convert.ToByte(fault.Code[4..],16);
        bool active=fault.Categories.Contains("active");
        bool lamp=fault.Categories.Contains("lamp");
        bool eventOnly=ftb==0x68;
        bool setup=NeedsSetup(fault,english.Text);
        (Urgency level,string reason)=(lamp,eventOnly) switch
        {
            (true,_) => (Urgency.Stop,"triageLamp"),
            (_,true) => (Urgency.Watch,"triageEvent"),
            _ when active && Critical.Contains(domain) => (Urgency.Stop,"triageCritical"),
            _ when fault.IsFault && setup => (Urgency.Plan,"triageCalibration"),
            _ when active || fault.Categories.Contains("pending") => (Urgency.Plan,"triageActive"),
            _ when fault.IsFault && Critical.Contains(domain) => (Urgency.Plan,"triageStoredCritical"),
            _ when fault.IsFault => (Urgency.Watch,"triageStored"),
            _ => (Urgency.Watch,"triageHistory")
        };
        string? hint=meaning.Note!=null ? null : eventOnly ? "hintEvent" : setup ? "hintSetup" : fault.IsHistory ? "hintHistory" :
            (ftb>>4) switch
            {
                1 => "hintCircuit",
                2 or 3 => "hintSignal",
                4 => "hintInternal",
                5 => "hintSetup",
                6 => "hintSignal",
                7 => "hintMechanical",
                8 => "hintBus",
                9 => "hintComponent",
                _ => null
            };
        return new(fault,level,reason,hint,setup,meaning);
    }

    /// <summary>The card: faults and history codes, most urgent first; codes only listed as supported are left out.</summary>
    public static List<TriageItem> Card(Catalog data,FaultCheck check,bool russian)
    {
        var book=new DtcBook(data);
        return check.Codes.Where(c=>c.IsFault || c.IsHistory).Select(c=>Of(data,book,c,russian,check.Profile))
            .OrderBy(t=>t.Level).ThenByDescending(t=>t.Fault.Categories.Contains("active")).ThenBy(t=>t.Fault.Module)
            .ThenBy(t=>t.Fault.Code).ToList();
    }
}

/// <summary>rc.9: "who complains about whom" — codes that say a module lost another one, with the other's state.</summary>
public sealed record Complaint(Fault Fault,string Target,string? TargetModule,string? TargetAddress,bool? TargetResponded,bool Ethernet);

public static class Topology
{
    // Names the code titles use for modules of the catalogue.
    private static readonly Dictionary<string,string> Alias=new()
    {
        ["IHU"]="DHU1201", ["TCAM"]="TCAM2_5G", ["FLR"]="FLR3", ["SUM"]="SUM2", ["HCML"]="HCML_GEN2", ["HCMR"]="HCMR_GEN2",
        ["DVR"]="DVR_12V", ["ECM"]="ECM_EV", ["DIM"]="DIS", ["PSCM"]="PSCM1670", ["RML"]="RML_12V"
    };
    private static readonly Regex Lost=new(@"^(?:Lost|Interrupted)\s+(?:UDP\s+|CANFD\s+)?[Cc]ommunication\s+[Ww]ith\s+(?<name>.+?)\s*$",RegexOptions.Compiled);
    private static readonly Regex Other=new(@"^(?:Incompatible IP [Bb]us [Ss]ignal [Rr]eceived [Ff]rom|Invalid Data Received From)\s+(?<name>.+?)\s*$|^(?<name>[A-Z][A-Za-z0-9]+) Not Connected On Ethernet$",RegexOptions.Compiled);

    public static List<Complaint> Of(Catalog data,FaultCheck check,IReadOnlyList<Module> modules)
    {
        var book=new DtcBook(data);
        List<Complaint> result=[];
        foreach (var fault in check.Codes.Where(c=>c.IsFault || c.IsHistory))
        {
            string text=book.Describe(fault.Code,false,fault.Module,check.Profile).Text??"";
            var match=Lost.Match(text);
            bool ethernet=text.Contains("UDP",StringComparison.Ordinal) || text.Contains("Ethernet",StringComparison.Ordinal) ||
                text.Contains("IP bus",StringComparison.OrdinalIgnoreCase);
            if (!match.Success) match=Other.Match(text);
            if (!match.Success) continue;
            string name=match.Groups["name"].Value;
            var acronym=Regex.Match(name,@"\(([A-Z][A-Z0-9]+)\)?\s*$");
            string key=acronym.Success ? acronym.Groups[1].Value : name.Split(' ')[^1];
            string id=Alias.GetValueOrDefault(key,key);
            var row=data.Find("modules",id);
            string? address=(string?)row?["address"], alternate=(string?)row?["alternate"];
            var found=modules.FirstOrDefault(m=>m.Address==address && m.Status!="not-equipped" && (m.Responded || alternate==null)) ??
                modules.FirstOrDefault(m=>alternate!=null && m.Address==alternate);
            result.Add(new(fault,name,row!=null ? (found?.Name??id) : null,found?.Address??address,
                found==null ? null : found.Responded,ethernet));
        }
        return result.OrderByDescending(c=>c.Fault.Categories.Contains("active")).ThenBy(c=>c.TargetModule??c.Target).ToList();
    }
}

/// <summary>rc.9: "copy of state" — the software and part numbers of every module, to keep before an update or repair and
/// compare after it. Serial numbers and the VIN are left out (they identify the car).</summary>
public sealed record SoftwareRow(string Address,string Module,string Did,string Value);

public static class SoftwareState
{
    public static List<SoftwareRow> Rows(Catalog data,IEnumerable<Module> modules,IEnumerable<Field> fields)
    {
        var rules=data.Get("identity","sea");
        var wanted=rules["software"]!.AsArray().Select(n=>(string)n!).ToHashSet();
        var names=modules.GroupBy(m=>m.Address).ToDictionary(g=>g.Key,g=>g.First().Name);
        return fields.Where(f=>wanted.Contains(f.Did) && f.Raw.Length>0 && !f.Missing && !string.IsNullOrWhiteSpace(f.Value))
            .DistinctBy(f=>(f.Address,f.Did)).OrderBy(f=>f.Address,StringComparer.Ordinal).ThenBy(f=>f.Did,StringComparer.Ordinal)
            .Select(f=>new SoftwareRow(f.Address,names.GetValueOrDefault(f.Address,f.Address),f.Did,f.Value!.Trim())).ToList();
    }

    public static string Csv(IEnumerable<SoftwareRow> rows)
    {
        static string Cell(string text)=>text.IndexOfAny([';','"','\n','\r'])<0 ? text : "\""+text.Replace("\"","\"\"")+"\"";
        var lines=rows.Select(r=>string.Join(";",Cell(r.Address),Cell(r.Module),Cell(r.Did),Cell(r.Value)));
        return "address;module;did;value\n"+string.Join("\n",lines)+"\n";
    }
}
