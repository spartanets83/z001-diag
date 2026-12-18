using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public record Diagnostic(string Source,string Detail,string Text,bool Cut);
public record Property(string Key,string Id,int Area,string Unit);
public record Measurement(string Key,int Area,string Unit,decimal? Value,DateTime At,string Source,string? Reason)
{
    public decimal[]? Elements {get;init;}
    public List<Diagnostic>? Diagnostics {get;init;}
    public bool Cached {get;init;}
    public decimal? Difference(Measurement? other,TimeSpan maxAge)=>
        other!=null && !Cached && !other.Cached && Key==other.Key && Unit==other.Unit && Area==other.Area &&
        Reason==null && other.Reason==null && (At-other.At).Duration()<=maxAge ?
        Value-other.Value:null;
}

public sealed partial class AdbClient
{
    public async Task<List<Measurement>> VehicleAsync(IEnumerable<Property> properties,CancellationToken token=default)
    {
        List<Measurement> values=[];
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(45));
        var dump=await ReadAsync(new(Query.CarDump),budget.Token);
        var dumpTime=DateTime.UtcNow;
        foreach(var p in properties.Take(32))
        {
            token.ThrowIfCancellationRequested();
            var query=new Request(Query.CarValue,p.Id,p.Area);
            var result=budget.IsCancellationRequested?new Output(Outcome.Timeout):await ReadAsync(query,budget.Token);
            string source=string.Join(" ",query.Build("MASK").Skip(2));
            var diagnostics=new List<Diagnostic>();
            var parsed=ParseValue(result.Text.Trim(),p);
            bool cached=false;
            var at=DateTime.UtcNow;
            if(result.Status!=Outcome.Ok || parsed.Detail!=null || result.Error.Length!=0)
                Capture(diagnostics,source,result,parsed.Detail??"adbFailed");
            if(result.Status!=Outcome.Ok)parsed=(null,"adbFailed");
            if(parsed.Items==null && !result.Truncated && result.Status!=Outcome.Denied)
            {
                const string fallback="shell dumpsys car_service";
                var candidates=dump.Text.Split('}').SkipLast(1).Where(x=>x.Contains("CarPropertyValue{",StringComparison.Ordinal))
                    .Select(x=>ParseValue(x[x.LastIndexOf("CarPropertyValue{",StringComparison.Ordinal)..]+"}",p))
                    .Where(x=>x.Detail is not ("adbProperty" or "adbArea")).Take(2).ToArray();
                if(result.Status==Outcome.Ok && parsed.Detail=="adbNoData" && dump.Status==Outcome.Ok &&
                    candidates.Length==1 && candidates[0].Items!=null)
                {
                    parsed=candidates[0];
                    source=fallback;
                    cached=true;
                    at=dumpTime;
                }
                if(!cached || dump.Error.Length!=0)Capture(diagnostics,fallback,dump,"adbNoData");
            }
            var number=parsed.Items is [var single]?single:(decimal?)null;
            values.Add(new(p.Key,p.Area,p.Unit,number,at,source,number!=null?null:
                result.Truncated || dump.Truncated?"adbCut":result.Status==Outcome.Ok?"adbNoData":"adbFailed")
                {Elements=parsed.Items,Diagnostics=diagnostics,Cached=cached});
        }
        var level=values.SingleOrDefault(v=>v.Key=="EV_BATTERY_LEVEL" && v.Area==0 && v.Unit=="Wh");
        var capacity=values.SingleOrDefault(v=>v.Key=="INFO_EV_BATTERY_CAPACITY" && v.Area==0 && v.Unit=="Wh");
        if(level?.Value is >=0 && capacity?.Value is >0 && !level.Cached && !capacity.Cached && level.Value<=capacity.Value &&
            (level.At-capacity.At).Duration()<=TimeSpan.FromSeconds(30))
            values.Add(new("SOC_DHU",0,"%",level.Value/capacity.Value*100,level.At,
                "EV_BATTERY_LEVEL / INFO_EV_BATTERY_CAPACITY × 100",null));
        return values;
    }

    private static void Capture(List<Diagnostic> list,string source,Output output,string detail)
    {
        foreach(var (stream,text) in new[]{("stdout",output.Text),("stderr",output.Error)})
        {
            var clean=text.Trim();
            if(clean.Length==0)continue;
            var buffer=new StringBuilder();
            int left=2048;
            foreach(var rune in clean.EnumerateRunes())
            {
                left-=rune.Utf8SequenceLength;
                if(left<0)break;
                buffer.Append(rune);
            }
            list.Add(new(source+" · "+stream,detail,buffer.ToString(),left<0 || output.Truncated));
        }
    }

    private static bool Id(string text,out uint value)
    {
        bool hex=text.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex?text[2..]:text,hex?NumberStyles.HexNumber:NumberStyles.None,
            CultureInfo.InvariantCulture,out value);
    }

    private static (decimal[]? Items,string? Detail) ParseValue(string text,Property property)
    {
        const string prefix="CarPropertyValue{";
        const string unknown="adbNoData";
        if(text.Length>8192)return (null,unknown);
        if(text.StartsWith(prefix,StringComparison.Ordinal))
        {
            if(!text.EndsWith('}'))return (null,"adbInvalid");
            var fields=new Dictionary<string,string>();
            foreach(string pair in Regex.Split(text[prefix.Length..^1],@",\s*(?=\w+\s*=)",
                RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
            {
                var parts=pair.Split('=',2,StringSplitOptions.TrimEntries);
                if(parts.Length!=2 || !fields.TryAdd(parts[0],parts[1]))return (null,"adbInvalid");
            }
            if(!Id(fields.GetValueOrDefault("mPropertyId",""),out var id) ||
                !Id(property.Id,out var expected) || id!=expected)return (null,"adbProperty");
            if(!Id(fields.GetValueOrDefault("mAreaId",""),out var area) || area!=property.Area)return (null,"adbArea");
            if(fields.TryGetValue("mStatus",out var status) && (!Id(status,out var code) || code!=0))
                return (null,"adbUnavailable");
            text=fields.GetValueOrDefault("mValue","");
        }
        else if(text.StartsWith("value",StringComparison.Ordinal) || text.StartsWith("mValue",StringComparison.Ordinal))
        {
            var parts=text.Split(['=',':'],2,StringSplitOptions.TrimEntries);
            if(parts.Length!=2 || parts[0] is not ("value" or "mValue"))return (null,unknown);
            text=parts[1];
        }
        string[] tokens=text.StartsWith('[') && text.EndsWith(']')?text[1..^1].Split(','):[text];
        var items=new decimal[tokens.Length];
        for(int i=0;i<tokens.Length;i++)
            if(!decimal.TryParse(tokens[i],NumberStyles.Float,CultureInfo.InvariantCulture,out items[i]))
                return (null,unknown);
        return (items,items.Length==1?null:"adbArray");
    }
}
