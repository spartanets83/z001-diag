using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public enum Grade { Unknown, Normal, Attention, Poor }
public record Rating(string Key,Grade Level,decimal? Value,string Unit,string Rule,string Context);
public record Assessment(decimal? Center,decimal? Sigma,int[] Outliers,int[] Hot,Rating[] Ratings)
{
    public Grade Overall
    {
        get
        {
            var worst=Ratings.Max(r=>r.Level);
            return worst==Grade.Normal && Ratings.Any(r=>r.Key=="cellSpread" && r.Level==Grade.Unknown)
                ?Grade.Unknown:worst;
        }
    }
    public static decimal Median(IEnumerable<decimal> values)
    {
        var a=values.Order().ToArray();
        return (a[a.Length/2]+a[(a.Length-1)/2])/2;
    }

    public static Assessment Evaluate(Catalog data,BatterySnapshot shot,string? chemistry,decimal? capacityPercent=null)
    {
        JsonNode Rule(string id)=>data.Get("thresholds",id)["definition"]!;
        List<Rating> rows=[];
        static decimal D(JsonNode n,string key)=>(decimal)n[key]!;
        void Rate(string key,decimal? value,string unit,JsonNode rule,string context,bool higher=false)
        {
            decimal normal=D(rule,higher?"normal_min":"normal_max");
            decimal attention=D(rule,higher?"attention_min":"attention_max");
            bool Meets(decimal limit)=>higher?value>=limit:value<=limit;
            rows.Add(new(key,value==null?Grade.Unknown:Meets(normal)?Grade.Normal:Meets(attention)?Grade.Attention:Grade.Poor,
                value,unit,$"{(higher?"≥":"≤")} {normal} / {attention}",context));
        }
        var i=shot.Number("pack_current");
        var soc=shot.Number("hv_soc");
        var spread=Rule("rest_conditions");
        var limits=chemistry is "LFP" or "NCM"?spread[chemistry]:null;
        bool resting=i.HasValue && Math.Abs(i.Value)<D(spread,"rest_a");
        if (limits!=null)
        {
            bool valid=resting && soc>=D(limits,"soc_min") && soc<=D(limits,"soc_max");
            Rate("cellSpread",valid?shot.Range?.Spread*1000:null,"mV",Rule("cell_delta_mv")[chemistry!]!,
                $"{chemistry} · SOC {limits["soc_min"]}–{limits["soc_max"]}% · |I| < {spread["rest_a"]} A");
        }
        else rows.Add(new("cellSpread",Grade.Unknown,null,"mV","","NCM / LFP ?"));
        var cells=shot.Cells;
        decimal? center=null,sigma=null;
        int[] weak=[];
        var deviation=Rule("single_cell_deviation_mv");
        if (cells is {Length:>0})
        {
            decimal m=Median(cells);
            center=m;
            sigma=Median(cells.Select(x=>Math.Abs(x-m)))*1.4826m;
            weak=Enumerable.Range(0,cells.Length).Where(k=>Math.Abs(cells[k]-m)>sigma*D(deviation,"sigma") &&
                Math.Abs(cells[k]-m)*1000>D(deviation,"normal_max")).Select(k=>k+1).ToArray();
        }
        Rate("weakGroups",resting && cells!=null?weak.Select(k=>Math.Abs(cells[k-1]-center!.Value)*1000).DefaultIfEmpty().Max():null,
            "mV",deviation,$"|I| < {spread["rest_a"]} A · {deviation["sigma"]}σ · "+string.Join(", ",weak.Select(k=>"#"+k)));
        var temperatures=shot.Temperatures;
        var thermal=Rule("temperature_spread_c");
        var middle=temperatures is {Length:>0}?Median(temperatures):0;
        int[] hot=temperatures==null?[]:Enumerable.Range(0,temperatures.Length)
            .Where(k=>Math.Abs(temperatures[k]-middle)>D(thermal,"normal_max")).Select(k=>k+1).ToArray();
        Rate("thermalSpread",Extremes.From(temperatures)?.Spread,"°C",thermal,string.Join(", ",hot.Select(k=>"#"+k)));
        var u=shot.Number("pack_voltage");
        Rate("isolation",u>0?shot.Number("isolation")*1000/u:null,"Ω/V",Rule("isolation_ohm_per_volt"),"R / U",true);
        Rate("health",shot.Number("soh_bms")??shot.Number("soh_obd"),"%",Rule("soh_percent"),
            shot.Number("soh_bms")==null?"OBD":"BMS",true);
        Rate("capacity",capacityPercent,"%",Rule("soh_percent"),"SOC BMS",true);
        var lv=shot.Number("supply_v_dd02")??shot.Number("low_volt_rail");
        var dcdc=shot.Number("dcdc");
        var rail=Rule("lv_dcdc_v");
        if (dcdc==1 && lv!=null)
        {
            var low=D(rail,"bad_below"); var high=D(rail,"bad_above");
            var band=rail["normal"]!;
            rows.Add(new("supply",lv<low || lv>high?Grade.Poor:
                lv>=(decimal)band[0]! && lv<=(decimal)band[1]!?Grade.Normal:Grade.Attention,
                lv,"V",$"{band[0]}–{band[1]} · {low}–{high}","DC-DC ON"));
        }
        else if(dcdc==0) Rate("supply",lv,"V",Rule("lv_rest_v"),"DC-DC OFF",true);
        else rows.Add(new("supply",Grade.Unknown,lv,"V","","DC-DC ?"));
        return new(center,sigma,weak,hot,rows.ToArray());
    }
}
