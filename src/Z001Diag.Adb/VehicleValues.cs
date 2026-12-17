using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public record Property(string Key,string Id,int Area,string Unit);
public record Measurement(string Key,int Area,string Unit,decimal? Value,DateTime At,string Source,string? Reason)
{
    public decimal? Difference(Measurement? other,TimeSpan maxAge)=>
        other!=null && Key==other.Key && Unit==other.Unit && Area==other.Area &&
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
        foreach(var p in properties.Take(32))
        {
            token.ThrowIfCancellationRequested();
            var query=new Request(Query.CarValue,p.Id,p.Area);
            var result=budget.IsCancellationRequested?new Output(Outcome.Timeout):await ReadAsync(query,budget.Token);
            string source=string.Join(" ",query.Build("MASK").Skip(2));
            decimal? number=result.Status==Outcome.Ok?ParseValue(result.Text):null;
            if(number==null && !result.Truncated && result.Status!=Outcome.Denied && dump.Status==Outcome.Ok)
            {
                string prefix=p.Key+"["+p.Area.ToString(CultureInfo.InvariantCulture)+"]=";
                var matches=dump.Text.Split('\n').Where(l=>l.StartsWith(prefix,StringComparison.Ordinal)).Take(2).ToArray();
                if(matches.Length==1)
                {
                    number=ParseValue(matches[0][prefix.Length..]);
                    source="shell dumpsys car_service · "+p.Key;
                }
            }
            values.Add(new(p.Key,p.Area,p.Unit,number,DateTime.UtcNow,source,number!=null?null:
                result.Truncated || dump.Truncated?"adbCut":result.Status==Outcome.Ok?"adbNoData":"adbFailed"));
        }
        var level=values.SingleOrDefault(v=>v.Key=="EV_BATTERY_LEVEL" && v.Area==0 && v.Unit=="Wh");
        var capacity=values.SingleOrDefault(v=>v.Key=="INFO_EV_BATTERY_CAPACITY" && v.Area==0 && v.Unit=="Wh");
        if(level?.Value is >=0 && capacity?.Value is >0 && level.Value<=capacity.Value &&
            (level.At-capacity.At).Duration()<=TimeSpan.FromSeconds(30))
            values.Add(new("SOC_DHU",0,"%",level.Value/capacity.Value*100,level.At,
                "EV_BATTERY_LEVEL / INFO_EV_BATTERY_CAPACITY × 100",null));
        return values;
    }

    private static decimal? ParseValue(string text)
    {
        if(text.Length>1024)return null;
        var m=Regex.Match(text,@"\A\s*(?:(?:value|mValue)\s*[:=]\s*)?([0-9]{1,10}(?:\.[0-9]{1,9})?)\s*\z",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        return m.Success?decimal.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):null;
    }
}
