using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public record ChargePoint(DateTime At,decimal? Soc,decimal? Current,decimal? Volts,decimal? Low,decimal? High,
    decimal? Counter,decimal? Limit,decimal? Pilot,string? State,decimal Skew,string? Missing=null)
{
    public decimal? Power=>-Current*Volts/1000;
    public static ChargePoint From(BatterySnapshot b)
    {
        var soc=b.Number("hv_soc");
        var volts=b.Number("pack_voltage");
        var at=b.Fields.GetValueOrDefault("pack_current")?.At??b.At;
        var missing=ChargeAnalysis.Channels.Select(id=>(id,status:b.Fields.GetValueOrDefault(id)?.Status??"missing"))
            .Where(x=>x.status!="Value").Select(x=>$"{x.id}={x.status}").ToList();
        if(soc is <0 or >100) {soc=null;missing.Add("hv_soc=range");}
        if(volts<=0) {volts=null;missing.Add("pack_voltage=range");}
        return new(at,soc,b.Number("pack_current"),volts,b.Temperatures?.Min(),b.Temperatures?.Max(),
            b.Number("charge_counter")/1000,b.Number("charge_power_limit_kw"),b.Number("pilot_duty"),
            b.Fields.GetValueOrDefault("charge_state")?.Text,
            (decimal)Math.Abs((at-(b.Fields.GetValueOrDefault("pack_voltage")?.At??at)).TotalSeconds),
            missing.Count==0?null:string.Join(", ",missing));
    }
}
public record Nominal(decimal Value,string Unit,string Basis,string Source);
public record EstimatedRating(int Groups,string Chemistry,decimal MinV,decimal MaxV,string Source,decimal Kwh)
{
    public decimal MidV=>(MinV+MaxV)/2;
    public decimal Ah=>Kwh*1000/(Groups*MidV);
}
public record Interruption(DateTime At,decimal Seconds,string Cause);
public record ChargeResult(decimal Delta,string? Reason,decimal? CounterAh,decimal? IntegratedAh,decimal? EnergyKwh,
    decimal? CounterHealth,decimal? IntegratedHealth,decimal? ErrorAh,decimal? ErrorKwh,
    decimal? Resistance,Interruption[] Pauses,Nominal? Reference,EstimatedRating? Estimate=null,
    decimal? StartSoc=null,decimal? EndSoc=null,decimal? MeanCurrent=null)
{
    public string SocSource=>"BMS";
    public decimal? Health=>CounterHealth??IntegratedHealth;
    public bool Inconsistent=>Estimate!=null && RawLower>100;
    public decimal? Lower=>Inconsistent?null:RawLower;
    private decimal? RawLower=>Math.Max(0,(CounterAh??IntegratedAh??0)-(ErrorAh??0))*100/Rating(false);
    public decimal? Upper=>Inconsistent?null:((CounterAh??IntegratedAh)+ErrorAh)*100/Rating(true);
    private decimal? Rating(bool high)=>Estimate is {} e?e.Kwh*1000/(e.Groups*(high?e.MaxV:e.MinV)):
        Reference is {Unit:"Ah",Value:>0}?Reference.Value:null;
    public bool Preliminary=>Estimate!=null || Reference?.Basis is not ("full" or "usable");
}

public static class ChargeAnalysis
{
    public static readonly IReadOnlySet<string> Channels=new HashSet<string>{
        "hv_soc","pack_current","pack_voltage","charge_counter","pack_temperatures","charge_power_limit_kw","pilot_duty","charge_state"};
    private static List<Interruption> FindPauses(Catalog data,IReadOnlyList<ChargePoint> points,decimal limit)
    {
        var rule=data.Get("thresholds","rest_conditions")["definition"]!;
        decimal rest=(decimal)rule["rest_a"]!;
        var active=points.Where(p=>-p.Current>rest).Select(p=>-p.Current!.Value);
        decimal enter=Math.Max(rest,Assessment.Median(active.DefaultIfEmpty(rest))*(decimal)rule["pause_fraction"]!);
        decimal exit=enter*(decimal)rule["exit_factor"]!;
        decimal resume=(decimal)rule["resume_s"]!,merge=(decimal)rule["merge_s"]!;
        List<Interruption> result=[];
        int start=-1,rising=-1;
        decimal Elapsed(int i,int j)=>(decimal)(points[j].At-points[i].At).TotalSeconds;
        void Close(int end)
        {
            if(start>=0 && end>start)
            {
                // Pilot and state can be sampled on the other side of either current transition.
                // The state and pilot may already show resumption in the last
                // low-current sample. Keep the duration tied to current.
                int until=end;
                if(end-start>1 && -points[end].Current>=exit)
                {
                    var last=points[end-1];
                    if(last.State=="charging" || (last.Pilot>0 && points[end].Pilot>0 &&
                        points[end-2].Pilot==0))until--;
                }
                var evidence=points.Skip(start+1).Take(until-start-1).ToArray();
                bool off=evidence.Any(p=>p.Pilot==0),on=evidence.Any(p=>p.Pilot>0);
                bool car=evidence.Any(p=>p.State?.StartsWith("paused",StringComparison.Ordinal)==true);
                bool conflict=off && on || evidence.Any(p=>p.State=="charging");
                result.Add(new(points[start].At,Elapsed(start,end),conflict?"unknown":off?"pilotOff":car?"carPause":"unknown"));
            }
            start=rising=-1;
        }
        for(int i=0;i<points.Count;i++)
        {
            if(i>0 && Elapsed(i-1,i)>limit) Close(i-1);
            if(points[i].Current is not {} measured) {Close(i-1);continue;}
            if(start<0)
            {
                if(-measured<enter)start=i;
                continue;
            }
            if(-measured>=exit)
            {
                if(rising<0)rising=i;
                if(Elapsed(rising,i)>=resume && Elapsed(rising,i)>merge) Close(rising);
            }
            else
            {
                if(rising>=0 && Elapsed(rising,i)>merge && Elapsed(rising,i)>=resume)
                {
                    Close(rising);
                    if(-measured<enter)start=i;
                }
                rising=-1;
            }
        }
        Close(rising>=0?rising:points.Count-1);
        return result;
    }

    public static ChargeResult Calculate(Catalog data,IReadOnlyList<ChargePoint> points,Nominal? nominal,BatterySnapshot? battery=null,string? chemistry=null)
    {
        var rule=data.Get("thresholds","capacity_estimate")["definition"]!;
        var precision=data.Get("thresholds","integration")["definition"]!;
        decimal limit=(decimal)rule["max_gap_s"]!;
        decimal minimum=(decimal)rule["min_delta_soc_percent"]!;
        bool Gap(ChargePoint[] series)
        {
            if(points.Count==0)return false;
            DateTime last=points[0].At;
            foreach(var p in series)
            {
                if((decimal)(p.At-last).TotalSeconds>limit)return true;
                last=p.At;
            }
            return (decimal)(points[^1].At-last).TotalSeconds>limit;
        }
        static decimal SpanSoc(ChargePoint[] series)=>series.Length==0?0:(series[^1].Soc-series[0].Soc)!.Value;
        var current=points.Where(p=>p.Current!=null && p.Soc!=null).ToArray();
        var counts=points.Where(p=>p.Counter!=null && p.Soc!=null).ToArray();
        var temps=points.Where(p=>p.Low!=null && p.High!=null).ToArray();
        decimal di=SpanSoc(current),dc=SpanSoc(counts);
        bool gapI=Gap(current),gapC=Gap(counts);
        bool ordered=points.Zip(points.Skip(1)).All(pair=>pair.Second.At>pair.First.At);
        bool increasing=counts.Zip(counts.Skip(1)).All(pair=>pair.Second.Counter>=pair.First.Counter);
        decimal? counter=!gapC && increasing && dc>=minimum?(counts[^1].Counter-counts[0].Counter)*100/dc:null;
        if(counter<=0)counter=null;
        bool voltage=current.Length>0 && current.All(p=>p.Volts>0);
        decimal amp=0,energy=0,edgeAh=0,edgeKwh=0,hours=0;
        List<decimal> resistance=[];
        var pauses=FindPauses(data,points,limit);
        string? reason=!ordered || Gap(temps)?"chargeGap":temps.Any(p=>p.Low<(decimal)rule["temp_c"]![0]! ||
            p.High>(decimal)rule["temp_c"]![1]!) || (temps.Length==0 && points.Count>0)?"chargeTemp":null;
        if(pauses.Any(p=>p.Seconds>limit))reason??="chargePause";
        for(int k=0;k<current.Length;k++)
        {
            var p=current[k];
            if(k==0) continue;
            var prev=current[k-1];
            decimal seconds=(decimal)(p.At-prev.At).TotalSeconds;
            if(seconds<=0 || seconds>limit) continue;
            decimal dt=seconds/3600;
            hours+=dt;
            amp-=(p.Current+prev.Current)!.Value*dt/2;
            decimal step=Math.Abs((p.Current-prev.Current)!.Value);
            edgeAh+=step*dt/2;
            if(!voltage)continue;
            energy+=(p.Power+prev.Power)!.Value*dt/2;
            edgeKwh+=Math.Abs((p.Power-prev.Power)!.Value)*dt/2;
            if(step>=(decimal)precision["step_a"]! && seconds<=(decimal)precision["sync_s"]! &&
                Math.Max(prev.Skew,p.Skew)<=(decimal)precision["skew_s"]! && (p.Volts-prev.Volts)*(p.Current-prev.Current)<0)
                resistance.Add(Math.Abs((p.Volts-prev.Volts)!.Value)*1000/step);
        }
        decimal delta=counter.HasValue?dc:di;
        decimal? integral=!gapI && di>=minimum && amp>0?amp*100/di:null;
        if(counter==null && integral==null)
            reason??=gapI || gapC?"chargeGap":Math.Max(dc,di)<minimum?"chargeDelta":"chargeDirection";
        decimal? r=gapI || !ordered || resistance.Count==0?null:Assessment.Median(resistance);
        if(reason!=null) return new(delta,reason,null,null,null,null,null,null,null,r,pauses.ToArray(),nominal);
        EstimatedRating? estimate=null;
        if(nominal is {Unit:"kWh",Value:>0,Basis:"unknown" or "full"} && chemistry!=null &&
            battery?.Cells is {Length:>0} cells && data.Get("fields","sea")["groups"]!.AsArray().Any(n=>(int)n! == cells.Length) &&
            data.Find("thresholds","nominal_"+chemistry) is {} range &&
            range["definition"] is {} definition && (decimal)definition["max_v"]! >= (decimal)definition["min_v"]!)
            estimate=new(cells.Length,chemistry,(decimal)definition["min_v"]!,(decimal)definition["max_v"]!,
                range["source"]!.ToString(),nominal.Value);
        decimal? rating=nominal is {Unit:"Ah",Value:>0}?nominal.Value:estimate?.Ah;
        decimal? Ratio(decimal? value)=>100*value/rating;
        decimal precisionSoc=(decimal)precision["soc_pp"]!;
        decimal? error=counter*precisionSoc/delta;
        decimal? kwh=null,energyError=null;
        if(integral.HasValue)
        {
            decimal scale=100/di;
            decimal measurement=scale*(edgeAh+hours*(decimal)precision["current_a"]!+amp*precisionSoc/di);
            error=Math.Max(error??0,Math.Max(measurement,Math.Abs((counter??integral.Value)-integral.Value)));
            if(voltage && energy>0)
            {
                kwh=energy*scale;
                energyError=scale*(edgeKwh+energy*precisionSoc/di+hours*current.Max(p=>p.Volts)*(decimal)precision["current_a"]!/1000+amp*(decimal)precision["volts_v"]!/1000);
            }
        }
        var result=new ChargeResult(delta,null,counter,integral,kwh,Ratio(counter),Ratio(integral),
            error,energyError,r,pauses.ToArray(),nominal,estimate,current.FirstOrDefault()?.Soc,
            current.LastOrDefault()?.Soc,hours>0?amp/hours:null);
        return result.Inconsistent?result with {CounterHealth=null,IntegratedHealth=null}:result;
    }
}
