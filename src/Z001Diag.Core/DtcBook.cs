using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public record Description(string? Text,string? Failure,string Source,string Confidence,bool Machine)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ManualReview {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public string? Original { get; init; }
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

    public Description Describe(string hex,bool russian)
    {
        var sae=Sae(hex);
        string lang=russian?"ru":"en";
        var row=data.Find("zeekr",sae)??data.Find("zeekr",sae[..5])??data.Find("generic",sae[..5])
            ??data.Find("categories",sae[..1]);
        var failure=data.Find("ftb","code-"+sae[6..]);
        bool? reviewed=(bool?)row?["manual_review"];
        bool originalOnly=russian && sae[0]=='P' && reviewed==false;
        return new(originalOnly?null:(string?)row?[lang],(string?)failure?[lang],(string?)row?["source"]??"",
            (string?)row?["status"]??"unknown",(bool?)row?["machine_translated"]==true)
        {
            ManualReview=reviewed,
            Original = russian && (bool?)row?["manual_review"] == false ? (string?)row["en"] : null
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
