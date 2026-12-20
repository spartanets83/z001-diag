using System.Net;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public record PackValue(string Id,string Address,string Did,string Raw,DateTime At,string Source,string Status,
    string Unit,decimal? Number=null,decimal[]? Array=null,string? Text=null);
public record Extremes(decimal Min,decimal Max,decimal Mean,int Lowest,int Highest)
{
    public decimal Spread=>Max-Min;
    public static Extremes? From(decimal[]? items)=>items is {Length:>0}
        ? new(items.Min(),items.Max(),items.Average(),Array.IndexOf(items,items.Min())+1,Array.IndexOf(items,items.Max())+1) : null;
}
public record BatterySnapshot(DateTime At,Dictionary<string,PackValue> Fields)
{
    public decimal? Number(string id)=>Fields.GetValueOrDefault(id)?.Number;
    public decimal[]? Cells=>Fields.GetValueOrDefault("cell_group_voltages")?.Array;
    public decimal[]? Temperatures=>Fields.GetValueOrDefault("pack_temperatures")?.Array;
    public Extremes? Range=>Extremes.From(Cells);
    public decimal? Power=>Number("pack_voltage")*Number("pack_current")/1000;
}

public sealed class BatteryReader(Catalog data,IDiagChannel channel,TimeProvider? clock=null,Func<ushort,bool?>? presence=null)
{
    private readonly JsonObject spec=data.Get("fields","sea");
    private DateTime Now=>(clock??TimeProvider.System).GetUtcNow().UtcDateTime;
    public IEnumerable<JsonObject> Definitions()=>spec["fields"]!.AsArray().Select(id=>data.Get("signals",id!.ToString()))
        .Concat(spec["extra"]!.AsArray().Select(n=>n!.AsObject()));

    public async Task<BatterySnapshot> Capture(CancellationToken token,bool demo=false,Action<BatterySnapshot>? partial=null,
        IReadOnlySet<string>? only=null)
    {
        var shot=new BatterySnapshot(Now,[]);
        var safety=System.Diagnostics.Stopwatch.StartNew();
        var cache=new Dictionary<(ushort,ushort),DiagReply?>();
        bool simulated=demo && (channel is not Connection link || link.Address is {} ip && IPAddress.IsLoopback(ip));
        foreach(var row in Definitions())
        {
            token.ThrowIfCancellationRequested();
            var id=row["id"]!.ToString();
            if (only!=null && !only.Contains(id)) continue;
            // Demo-only formulas exist for the simulator alone; on a vehicle they are not listed at all.
            if ((bool?)row["demo_only"]==true && !simulated) continue;
            if (channel is Connection connection && safety.ElapsedMilliseconds>=1500)
            {
                await connection.Refresh(token);
                safety.Restart();
            }
            if (channel is Connection actual && actual.Stop)
            {
                if (actual.Moving || actual.Status.Volts < actual.Safety.Stop) break;
                await actual.EnsureStationary(token);
            }
            var address=row["modules"]![0]!.ToString();
            var code=row["did"]!.ToString();
            var key=(Connection.Hex(address),Connection.Hex(code));
            bool absent=false;
            if (channel is Connection located && (bool?)row["demo_only"]!=true)
            {
                // З7-2, З7-10: a silent module is not polled; its declared alternate (0x1635 → 0x1695) is read instead.
                key=(await located.Locate(key.Item1,token),key.Item2);
                absent=located.Present(key.Item1)==false;
                address=key.Item1.ToString("X4");
            }
            else if (presence!=null && (bool?)row["demo_only"]!=true)
            {
                // A replayed inspection knows presence from its module survey, not from a live connection.
                ushort target=key.Item1;
                if (presence(target)==false && data.Rows("modules").FirstOrDefault(m=>(string?)m["address"] is {} a &&
                        Connection.Hex(a)==target)?["alternate"] is {} other && presence(Connection.Hex(other.ToString()))==true)
                    target=Connection.Hex(other.ToString());
                key=(target,key.Item2);
                absent=presence(target)==false;
                address=target.ToString("X4");
            }
            var unit=(row["unit"]??row["repeat"]?["unit"])?.ToString().Trim()??"";
            var value=new PackValue(id,address,code,"",Now,row["source"]!.ToString(),"noFormula",unit);
            if ((bool?)row["demo_only"]==true && !simulated)
                value=value with {Address="",Did=""};
            else if (data.Hazards.Any(h=>(h.Target,h.Did)==key)) value=value with {Status="blocked"};
            else if (absent) value=value with {Status="absent"};
            else
            {
                if (!cache.TryGetValue(key,out var response))
                {
                    response=(await channel.ReadAsync(key.Item1,ReadRequest.Identifiers(key.Item2),token)).FirstOrDefault();
                    cache[key]=response;
                }
                var bytes=response?.Bytes;
                value=value with {At=Now,Raw=Convert.ToHexString(bytes??[])};
                if (bytes is [0x62,var hi,var lo,..] && (hi<<8|lo)==key.Item2 && response!.Source==key.Item1)
                    value=Decode(row,bytes[3..],value);
                else value=value with {Status=bytes is [0x7f,0x22,var nrc]?$"NRC {nrc:X2}":response?.Nack is byte nack?$"NACK {nack:X2}":"no-response"};
            }
            shot.Fields[id]=value;
            partial?.Invoke(shot);
        }
        if (shot.Cells is {} cells && shot.Number("pack_voltage") is >0 and var volts &&
            Math.Abs(cells.Sum()-volts)>volts*(decimal)spec["sum_tolerance"]!)
        {
            var v=shot.Fields["cell_group_voltages"];
            shot.Fields[v.Id]=v with {Array=null,Status="sumMismatch"};
            var voltage=shot.Fields["pack_voltage"];
            shot.Fields[voltage.Id]=voltage with {Number=null,Status="sumMismatch"};
        }
        return shot;
    }

    private PackValue Decode(JsonObject row,byte[] bytes,PackValue field)
    {
        row=Decoder.ForModule(row,field.Address);
        var id=field.Id;
        field=field with {Raw=Convert.ToHexString(bytes)};
        if (id is "soce" or "socr" && bytes.Length!=3) return field with {Status="LengthMismatch"};
        // A value that shares its DID with others (4907/4908: index, then voltage) may be followed by more bytes.
        bool shared=row["offset"]!=null && row["len"] is {} part && bytes.Length>(int)part+(int)row["offset"]! &&
            (id.StartsWith("cell_m",StringComparison.Ordinal) || id.EndsWith("_index",StringComparison.Ordinal));
        if (!shared && row["variants"]==null && row["len"] is {} len && bytes.Length!= (int)len+((int?)row["offset"]??0) &&
            id is not ("soce" or "pilot_duty"))
            return field with {Status="LengthMismatch"};
        var decoded=Decoder.Decode(row,bytes);
        if (row["repeat"]!=null)
        {
            // A fixed array (001 2024: 210 places, 186 groups, tail 0000) keeps its places after the last group.
            bool slots=row["repeat"]?["slots"] is {} places && bytes.Length==(int)places*2;
            if (decoded.Value is not List<object?> list || list.Count==0 ||
                id=="cell_group_voltages" && !slots && bytes.Length!=list.Count*2 || list.Any(n=>n is not decimal) ||
                id=="cell_group_voltages" && !spec["groups"]!.AsArray().Any(n=>(int)n! == list.Count))
                return field with {Status="ambiguousLength"};
            var items=list.Cast<decimal>().ToArray();
            var limits=id=="cell_group_voltages"?("cell_min_v","cell_max_v"):("temp_min","temp_max");
            if (id.StartsWith("cell_soh",StringComparison.Ordinal) ? items.Any(x=>x is < 50m or > 110m) :
                id=="cell_capacities" ? items.Any(x=>x is < 50m or > 400m) :
                items.Any(x=>x<(decimal)spec[limits.Item1]! || x>(decimal)spec[limits.Item2]!))
                return field with {Status="ambiguousScale"};
            return field with {Status="Value",Array=items};
        }
        if (decoded.Status!=ReadingStatus.Value) return field with {Status=decoded.Status.ToString()};
        return field with {Number=decoded.Value as decimal?,Text=decoded.Value as string,Status="Value"};
    }
}
