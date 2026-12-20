using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public record Description(string? Text,string? Failure,string Source,string Confidence,bool Machine)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ManualReview {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public string? Original { get; init; }
    /// <summary>What the code usually means for the owner (zeekr.yaml), when known.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }
    /// <summary>Code and meaning in one line: base meaning, then the failure type.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Meaning => string.Join(" — ", new[] { Text ?? Original, Failure }.Where(s => !string.IsNullOrEmpty(s)));
}
public record DomainSummary(string Domain,string[] Responded,string[] Silent,string[] Lost);

public sealed class DtcBook(Catalog data)
{
    private const string Systems="PCBU";
    public static string Sae(string hex)
    {
        if (hex.Length!=6 || !hex.All(Uri.IsHexDigit)) throw new FormatException("Invalid DTC");
        int first=Convert.ToInt32(hex[..1],16);
        return $"{Systems[first>>2]}{first&3}{hex[1..4]}-{hex[4..]}".ToUpperInvariant();
    }

    public static string Hex(string code)
    {
        code=code.ToUpperInvariant();
        if (code.Length==6 && code.All(Uri.IsHexDigit)) return code;
        if (code.Length!=8 || code[5]!='-' || !Systems.Contains(code[0]) || code[1] is <'0' or >'3' ||
            !code[2..5].All(Uri.IsHexDigit) || !code[6..].All(Uri.IsHexDigit)) throw new FormatException("Invalid DTC");
        int first=4*Systems.IndexOf(code[0])+code[1]-'0';
        return $"{first:X}{code[2..5]}{code[6..]}";
    }

    /// <summary>SAE J2012 ranges a manufacturer defines itself: P1, P3 outside P34–P39, B1, B2, C1, C2, U1, U2 (as notes per module).</summary>
    public static bool Maker(string sae)=>sae switch
    {
        ['P','1',..] or ['P','3',<'4' or >'9',..] => true,
        ['B' or 'C' or 'U','1' or '2',..] => true,
        _ => false
    };

    /// <summary>The SAE J2012 group of a failure type byte without its own entry (00, 9A, A1 …).</summary>
    private static string FailureRange(byte value)=>value switch
    {
        0=>"range-0x00",
        <=0x0f=>"range-0x01-0x0F",
        >=0xa0 and <=0xef=>"range-0xA0-0xEF",
        >=0xf0=>"range-0xF0-0xFF",
        _=>$"range-0x{value&0xf0:X2}-0x{value|0x0f:X2}"
    };

    // Stage 7, trip 3: zeekr.yaml holds meanings checked above 90 % confidence; an entry may name the modules
    // it applies to (the parking sensor family is known for WAM only).
    private JsonObject? Zeekr(string id,string? module)
    {
        var row=data.Find("zeekr",id);
        if(row?["modules"] is JsonArray modules && (module==null || !modules.Any(m=>(string?)m==module)))return null;
        return row;
    }

    // Stage 7: the Zeekr 001 2021-2023 table (zeekr-2023.yaml) names the codes of each module; a row lists the vehicle
    // profiles it holds for, and "ANY:<code>" rows hold the code numbers every module shares (all but U2F00-U2FFF).
    private JsonObject? Table(string code,string? module,string? profile)
    {
        if(profile==null)return null;
        bool Fits(JsonObject? row)=>row?["profiles"] is JsonArray list && list.Any(p=>(string?)p==profile);
        var own=module==null?null:data.Find("zeekr-2023",$"{module}:{code}");
        if(own!=null)return Fits(own)?own:null;
        var any=data.Find("zeekr-2023",$"ANY:{code}");
        return Fits(any)?any:null;
    }

    public Description Describe(string hex,bool russian,string? module=null,string? profile=null)
    {
        var sae=Sae(hex);
        string lang=russian?"ru":"en";
        var hand=Zeekr(sae,module)??Zeekr(sae[..5],module);
        var table=hand==null?Table(sae[..5],module,profile):null;
        var known=hand??table;
        var generic=known==null?data.Find("generic",sae[..5]):null;
        var row=known??generic??data.Find("categories",sae[..1]);
        var failure=data.Find("ftb","code-"+sae[6..])??data.Find("ftb",FailureRange(Convert.ToByte(sae[6..],16)));
        bool? reviewed=(bool?)row?["manual_review"];
        bool originalOnly=russian && sae[0]=='P' && reviewed==false;
        string? text=originalOnly?null:(string?)row?[lang];
        if(known==null && generic==null && Maker(sae) && data.Find("categories","maker") is {} maker)
            text=$"{(string?)data.Find("categories",sae[..1])?[lang]}: {(string?)maker[lang]}";
        return new(text,(string?)failure?[lang],(string?)row?["source"]??"",
            (string?)row?["status"]??"unknown",(bool?)row?["machine_translated"]==true)
        {
            ManualReview=reviewed,
            Original = russian && ((bool?)row?["manual_review"] == false || table!=null) ? (string?)row!["en"] : null,
            Note = (string?)known?["note_"+lang]
        };
    }

    public DomainSummary[] Domains(IEnumerable<Module> modules,IEnumerable<(string Address,string Code)> codes)
    {
        var lost=codes.Where(c=>Sae(c.Code).StartsWith("U0",StringComparison.Ordinal)).ToLookup(c=>c.Address);
        return modules.Where(m=>m.Status!="not-equipped")
            .GroupBy(m=>(string?)data.Find("modules",m.Name)?["domain"]??"unknown")
            .Select(g=>new DomainSummary(g.Key,g.Where(m=>m.Responded).Select(m=>m.Name).ToArray(),
                g.Where(m=>!m.Responded).Select(m=>m.Name).ToArray(),
                g.SelectMany(m=>lost[m.Address].Select(c=>$"{m.Name} {m.Address} · {Sae(c.Code)}")).ToArray())).ToArray();
    }
}
