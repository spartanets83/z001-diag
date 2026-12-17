using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public record ChargePoint(DateTime At,decimal Soc,decimal Current,decimal Volts,decimal? Low,decimal? High,
    decimal? Counter,decimal? Limit,decimal? Pilot,string? State,decimal Skew)
{
    public decimal Power=>-Current*Volts/1000;
    public static ChargePoint? From(BatterySnapshot b)
    {
        if(b.Number("hv_soc") is not {} soc || b.Number("pack_current") is not {} current ||
            b.Number("pack_voltage") is not {} volts || volts<=0 || soc is <0 or >100) return null;
        var at=b.Fields["pack_current"].At;
        return new(at,soc,current,volts,b.Temperatures?.Min(),b.Temperatures?.Max(),
            b.Number("charge_counter")/1000,b.Number("charge_power_limit_kw"),b.Number("pilot_duty"),
            b.Fields.GetValueOrDefault("charge_state")?.Text,(decimal)Math.Abs((at-b.Fields["pack_voltage"].At).TotalSeconds));
    }
}
public record Nominal(decimal Value,string Unit,string Basis,string Source);
public record Interruption(DateTime At,decimal Seconds,string Cause);
public record ChargeResult(decimal Delta,string? Reason,decimal? CounterAh,decimal? IntegratedAh,decimal? EnergyKwh,
    decimal? CounterHealth,decimal? IntegratedHealth,decimal? EnergyHealth,decimal? ErrorAh,decimal? ErrorKwh,
    decimal? Resistance,Interruption[] Pauses,Nominal? Reference)
{
    public string SocSource=>"BMS";
    public decimal? Health=>CounterHealth??IntegratedHealth??EnergyHealth;
    public bool Preliminary=>Reference?.Basis is not ("full" or "usable");
}

public static class ChargeAnalysis
{
    public static readonly IReadOnlySet<string> Channels=new HashSet<string>{
        "hv_soc","pack_current","pack_voltage","charge_counter","pack_temperatures","charge_power_limit_kw","pilot_duty","charge_state"};
    public static ChargeResult Calculate(Catalog data,IReadOnlyList<ChargePoint> points,Nominal? nominal)
    {
        var rule=data.Get("thresholds","capacity_estimate")["definition"]!;
        var precision=data.Get("thresholds","integration")["definition"]!;
        decimal start=points.Count==0?0:points[0].Soc;
        decimal delta=points.Count==0?0:points[^1].Soc-start;
        decimal limit=(decimal)rule["max_gap_s"]!;
        decimal amp=0,energy=0,edgeAh=0,edgeKwh=0,hours=0;
        List<decimal> resistance=[];
        List<Interruption> pauses=[];
        ChargePoint? paused=null;
        string? reason=null;
        bool counterValid=points.All(p=>p.Counter!=null);
        for(int k=0;k<points.Count;k++)
        {
            var p=points[k];
            if(p.Low==null || p.High==null || p.Low<(decimal)rule["temp_c"]![0]! || p.High>(decimal)rule["temp_c"]![1]!)
                reason??="chargeTemp";
            if(p.Current>=0) paused??=p;
            if(paused!=null && (p.Current<0 || k==points.Count-1))
            {
                decimal length=(decimal)(p.At-paused.At).TotalSeconds;
                if(length>limit) reason??="chargePause";
                pauses.Add(new(paused.At,length,paused.Pilot==0?"pilotOff":
                    paused.State?.StartsWith("paused",StringComparison.Ordinal)==true?"carPause":"unknown"));
                paused=null;
            }
            if(k==0) continue;
            var prev=points[k-1];
            if(p.Counter<prev.Counter) counterValid=false;
            decimal seconds=(decimal)(p.At-prev.At).TotalSeconds;
            if(seconds<=0 || seconds>limit) reason??="chargeGap";
            decimal dt=seconds/3600;
            hours+=dt;
            amp-=(p.Current+prev.Current)*dt/2;
            energy+=(p.Power+prev.Power)*dt/2;
            decimal step=Math.Abs(p.Current-prev.Current);
            edgeAh+=step*dt/2;
            edgeKwh+=Math.Abs(p.Power-prev.Power)*dt/2;
            if(step>=(decimal)precision["step_a"]! && seconds<=(decimal)precision["sync_s"]! &&
                Math.Max(prev.Skew,p.Skew)<=(decimal)precision["skew_s"]! && (p.Volts-prev.Volts)*(p.Current-prev.Current)<0)
                resistance.Add(Math.Abs(p.Volts-prev.Volts)*1000/step);
        }
        if(delta<(decimal)rule["min_delta_soc_percent"]!) reason="chargeDelta";
        else if(amp<=0 || energy<=0) reason??="chargeDirection";
        decimal? r=resistance.Count==0?null:Assessment.Median(resistance);
        if(reason!=null) return new(delta,reason,null,null,null,null,null,null,null,null,r,pauses.ToArray(),nominal);
        decimal scale=100/delta;
        decimal? counter=counterValid?(points[^1].Counter-points[0].Counter)*scale:null;
        if(counter<=0) counter=null;
        decimal? Ratio(decimal? estimate,string unit)=>nominal is {Value:>0} && nominal.Unit==unit?100*estimate/nominal.Value:null;
        decimal socError=(decimal)precision["soc_pp"]!/delta;
        decimal error=scale*(edgeAh+hours*(decimal)precision["current_a"]!+amp*socError);
        if(counter.HasValue) error=Math.Max(error,Math.Abs(counter.Value-amp*scale));
        decimal energyError=scale*(edgeKwh+energy*socError+hours*points.Max(p=>p.Volts)*(decimal)precision["current_a"]!/1000+amp*(decimal)precision["volts_v"]!/1000);
        return new(delta,null,counter,amp*scale,energy*scale,Ratio(counter,"Ah"),Ratio(amp*scale,"Ah"),
            Ratio(energy*scale,"kWh"),error,energyError,r,pauses.ToArray(),nominal);
    }
}
