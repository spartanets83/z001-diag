using Z001Diag.Protocols;

namespace Z001Diag.Core;

public record Fault(string Address,string Module,string Code, byte Status,byte Available,byte? PermanentStatus,
    byte? PermanentMask, string[] Categories)
{
    public string Sae => DtcBook.Sae(Code);
    [System.Text.Json.Serialization.JsonIgnore]
    public string? NoteAddress => Sae switch
    {
        ['P', '1', ..] or ['P', '3', < '4' or > '9', ..] => Address,
        ['B' or 'C' or 'U', '1' or '2', ..] => Address,
        _ => null
    };
    public bool Permanent => PermanentStatus.HasValue;
    public bool?[] Bits => Enumerable.Range(0,8).Select(i=>(Available & 1<<i)==0 ? (bool?)null : (Status & 1<<i)!=0).ToArray();
    public string Key => Address+"/"+Code;
}

public record CheckedModule(string Address,string Module,string Domain,string State,byte Mask,byte? Available=null,
    byte? PermanentMask=null,string[]? Supported=null,byte? SupportedMask=null)
{
    public bool Complete=>State=="ok";
}

public record FaultDetails(string Address,string Code,List<DtcPart> Snapshots,List<DtcPart> Extended,byte? Detection,
    string[] Issues,DateTime? SnapshotReadAt=null);

public record FaultResponse(string Address,string Request,DateTime At,byte[] Raw,byte? Nack,byte? Nrc,string? Issue);

public sealed record FaultCheck(int Id,string Vin,string Profile,DateTime At)
{
    public string State { get; set; }="active";
    public List<CheckedModule> Modules { get; init; }=[];
    public List<Fault> Codes { get; init; }=[];
    public List<FaultDetails> Details { get; init; }=[];
    public int Count(string category)=>Codes.Count(c=>c.Categories.Contains(category));
    public static bool SameVehicle(string a,string b)=>a is { Length:17 } && a==b &&
        a.All(x=>(char.IsAsciiDigit(x) || char.IsAsciiLetterUpper(x)) && x is not ('I' or 'O' or 'Q')) && a.Distinct().Skip(1).Any();

    public static FaultDiff Compare(FaultCheck before,FaultCheck after)
    {
        if (!SameVehicle(before.Vin,after.Vin)) throw new ArgumentException("VIN");
        var a=before.Codes.ToDictionary(c=>c.Key);
        var b=after.Codes.ToDictionary(c=>c.Key);
        var result=new FaultDiff([],[],[],[]);
        foreach (var key in a.Keys.Union(b.Keys))
        {
            var code=b.GetValueOrDefault(key)??a[key];
            var left=before.Modules.Find(m=>m.Address==code.Address);
            var right=after.Modules.Find(m=>m.Address==code.Address);
            if (a.ContainsKey(key) && b.ContainsKey(key)) result.Remaining.Add(code);
            else if (left?.Complete!=true || right?.Complete!=true || left.Mask!=right.Mask ||
                left.Available!=right.Available || left.PermanentMask!=right.PermanentMask ||
                left.SupportedMask!=right.SupportedMask) result.Uncertain.Add(code);
            else if (a.ContainsKey(key)) result.Disappeared.Add(code);
            else result.Appeared.Add(code);
        }
        return result;
    }

    public static (DateTime? First,int Count) History(IEnumerable<FaultCheck> checks,string vin,Fault fault)
    {
        var dates=checks.Where(c=>SameVehicle(vin,c.Vin) && c.Codes.Any(f=>f.Key==fault.Key))
            .Select(c=>c.At).ToList();
        return (dates.Count==0 ? null : dates.Min(),dates.Count);
    }
}
public record FaultDiff(List<Fault> Appeared,List<Fault> Disappeared,List<Fault> Remaining,List<Fault> Uncertain);
