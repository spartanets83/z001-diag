using System.Text.Json.Nodes;
using Z001Diag.Core;

namespace Z001Diag.Simulator;

public sealed class Charging
{
    private readonly Dictionary<(ushort,string),string> mapping=[];
    private readonly TimeProvider time;
    private readonly DateTimeOffset start;
    private readonly JsonObject scenario;
    private readonly int groups;
    public Charging(Catalog data,string mode,int groups,TimeProvider? clock=null)
    {
        time=clock??TimeProvider.System;
        start=time.GetUtcNow();
        this.groups=groups;
        scenario=data.Get("charging",mode);
        var spec=data.Get("fields","sea");
        foreach (var row in spec["fields"]!.AsArray().Select(n=>data.Get("signals",n!.ToString()))
                     .Concat(spec["extra"]!.AsArray().Select(x=>x!.AsObject())))
            mapping.TryAdd((Connection.Hex(row["modules"]![0]!.ToString()),row["did"]!.ToString()),row["id"]!.ToString());
        if (D("actual_ah")<=0 || D("actual_ah")!=D("nominal_ah")*D("soh")/100 || groups<D("weak"))
            throw new InvalidDataException(mode);
    }
    private decimal D(string name)=>(decimal)scenario[name]!;
    public string? Get(ushort target,string did)
    {
        if(!mapping.TryGetValue((target,did),out string? id)) return null;
        decimal seconds=Math.Max(0,(decimal)(time.GetUtcNow()-start).TotalSeconds);
        decimal paused=Math.Clamp(seconds-D("pause_at"),0,D("pause_s"));
        decimal initial=D("start_soc");
        decimal elapsed=seconds-paused;
        decimal taper=scenario["mode"]!.ToString()=="DC"?0.1m:0;
        decimal ramp=Math.Min(elapsed,630);
        decimal delivered=D("current")*(ramp*(1+taper-taper*ramp/630)+(elapsed-ramp)*(1-taper));
        decimal ah=Math.Min((100-initial)*D("actual_ah")/100,delivered/3600);
        decimal soc=initial+100*ah/D("actual_ah");
        bool rest=D("current")==0;
        bool active=!rest && soc<100 && (seconds<D("pause_at") || paused==D("pause_s"));
        decimal current=active?D("current")*(1+taper-2*taper*ramp/630):0;
        decimal sensor=-current;
        if(!rest) sensor+=D("offset_a")+D("noise_a")*(decimal)Math.Sin((double)seconds*Math.PI/4);
        decimal Ocv(decimal percent)=>groups*(3.37m+0.006m*percent+0.000015m*percent*percent)-D("loss_mv")/1000;
        decimal voltage=Ocv(soc)+current*D("resistance_ohm");
        decimal averageOcv=(Ocv(initial)+4*Ocv((initial+soc)/2)+Ocv(soc))/6;
        decimal a=1+taper,b=1+taper-2*taper*ramp/630;
        decimal loss=D("current")*D("current")*D("resistance_ohm")*
            (ramp*(a*a+a*b+b*b)/3+(elapsed-ramp)*b*b)/3600;
        decimal energy=(ah*averageOcv+loss)/1000;
        static string Hex(decimal n,int width=1)=>decimal.ToInt32(decimal.Round(n)).ToString("X"+(2*width));
        string Cells()
        {
            int total=(int)decimal.Round(voltage*1000+D("loss_mv"));
            return string.Concat(Enumerable.Range(1,groups).Select(i=>
                Hex(total/groups+(i<=total%groups?1:0)-(i==D("weak")?D("loss_mv"):0),2)));
        }
        return id switch
        {
            "hv_soc"=>Hex(soc*500,2),
            "display_soc"=>Hex(Math.Clamp((soc-3)*100/94,0,100)*100,2),
            "cell_soc_min" or "cell_soc_max" or "cell_soc_avg"=>"00"+Hex((soc+(id=="cell_soc_min"?-0.5m:id=="cell_soc_max"?0.5m:0))*1000000,4),
            "pack_current"=>Hex(16384+sensor*10,2),
            "pack_voltage"=>Hex(voltage*100,groups>110?3:2),
            "cell_group_voltages"=>Cells(),
            "pack_temperatures"=>string.Concat(Enumerable.Range(1,28).Select(i=>
                Hex((70+ah/10+(i==D("hot")?D("excess_c"):0))*100,2))),
            "charge_counter"=>Hex(1000000+ah*1000,4),
            "discharge_counter"=>Hex(D("actual_ah")*100000,4),
            "charge_energy_counter"=>Hex(10000+energy*10,3),
            "charge_power_limit_kw"=>Hex((scenario["mode"]!.ToString()=="AC"?15:300)*1000000,4),
            "discharge_power_limit_kw"=>Hex(350000000,4),
            "charge_state"=>rest?"00":active?"03":"02",
            "charging_flag"=>active?"00":"01",
            "pilot_duty"=>active?(scenario["mode"]!.ToString()=="AC"?"35":"05"):"00",
            "soh_bms"=>Hex(D("soh")*100,2),
            "soh_obd"=>Hex(D("soh")*2.55m),
            "soce"=>"03"+Hex(D("soh")*2.55m)+Hex(D("soh")*2.55m),
            "isolation"=>"03E8",
            "dcdc"=>rest?"00":"01",
            "hvil" or "contactors" or "cem_state"=>"01",
            "supply_v_dd02" or "lv_sensor" or "cem_voltage"=>rest?"33":"38",
            "low_volt_rail"=>Hex(rest?12750:14000,2),
            "last_charge_energy"=>Hex(32000,3),
            "last_charge_avg_power"=>Hex(7500,2),
            _=>null
        };
    }
}
