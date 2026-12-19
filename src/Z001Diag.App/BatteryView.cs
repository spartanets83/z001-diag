using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    public BatterySnapshot? Battery {get;internal set;}
    public Assessment? Assessment {get;internal set;}
    internal string? Chemistry;
    internal void EvaluateBattery()
    {
        if (Battery!=null)
        {
            Assessment=Core.Assessment.Evaluate(Data,Battery,EffectiveChemistry,Charge?.Health);
            SaveEnergy();
        }
        Changed?.Invoke();
    }

    [RelayCommand(IncludeCancelCommand=true)]
    private async Task BatteryAsync(CancellationToken token)
    {
        if (Working || Link is not {} link) return;
        Working=true;
        Operation="readBattery";
        Warning="";
        Changed?.Invoke();
        try
        {
            await CaptureBattery(token);
            RefreshAlerts();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){Warning="cancelled";}
        catch(Exception ex){Error(ex);}
        finally {Finish();}
    }
}

public sealed partial class Shell
{
    private IBrush Tone(Grade grade)=>grade switch
    {
        Grade.Poor=>Brush(Dark?"#FF9990":"#B62A24"),
        Grade.Attention=>Brush(Dark?"#FFCE74":"#935700"),
        Grade.Normal=>Accent,_=>Sub
    };
    private Control Heat(decimal[] values,int[] marked,bool cells)
    {
        var wrap=new WrapPanel();
        decimal center=Assessment.Median(values);
        var unit=" "+Unit(cells?"V":"°C");
        for(int i=0;i<values.Length;i++)
        {
            decimal delta=values[i]-center;
            bool alert=marked.Contains(i+1);
            var tip=$"#{i+1} · {F(values[i])}{unit} · Δ {F(delta*(cells?1000:1))}{(cells?" "+Unit("mV"):unit)}";
            var tile=new Border{Width=cells?36:54,Height=26,Margin=new Thickness(1.5),CornerRadius=new CornerRadius(4),
                Background=Brush(alert?"#B53425":delta<0?"#275B8A":delta>0?"#856127":"#14645B"),
                Child=new TextBlock{Text=cells?(i+1).ToString():F(values[i],"0.#"),FontSize=12,Foreground=Brushes.White,
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            ToolTip.SetTip(tile,tip);
            wrap.Children.Add(tile);
        }
        return wrap;
    }
    private Control Distribution(decimal[] cells)
    {
        var bins=cells.GroupBy(v=>decimal.Round(v*1000)).OrderBy(g=>g.Key).ToArray();
        var bars=Row();
        int max=bins.Max(g=>g.Count());
        foreach(var bin in bins)
        {
            var bar=new Border{Width=36,Height=Math.Max(2,62d*bin.Count()/max),Background=Accent,VerticalAlignment=VerticalAlignment.Bottom};
            var stack=Column(Label(bin.Count().ToString(),12),bar,Label(F(bin.Key),12));
            stack.VerticalAlignment=VerticalAlignment.Bottom;
            bars.Children.Add(stack);
        }
        return new ScrollViewer{Content=bars,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
    }
    internal bool historyVisible;
    private int metric;
    private Control TrendChart()
    {
        var titles=T("trendMetrics").Split(';');
        var plot=new ScottPlot.Avalonia.AvaPlot{Height=210};
        var points=vm.Trend.OrderBy(t=>t.At).ToArray();
        decimal? Value(Wear w)=>metric switch {0=>w.Health,1=>w.Estimate,2=>w.CapacityAh,3=>w.SpreadMv,_=>w.SupplyV};
        for(int i=0;i<points.Length;)
        {
            if(Value(points[i])==null){i++;continue;}
            int first=i++;
            while(i<points.Length && Value(points[i])!=null)i++;
            var run=points[first..i];
            plot.Plot.Add.Scatter(run.Select(p=>p.At.ToLocalTime().ToOADate()).ToArray(),
                run.Select(p=>(double)Value(p)!.Value).ToArray());
        }
        var dates=points.Select(p=>p.At.ToLocalTime()).Distinct().ToArray();
        var ticks=new ScottPlot.TickGenerators.NumericManual();
        bool sameDay=dates.Length>0 && dates[0].Date==dates[^1].Date;
        DateTime? lastTick=null;
        foreach(var date in dates)
        {
            if(lastTick!=null && (date-lastTick.Value).TotalSeconds<(dates[^1]-dates[0]).TotalSeconds/5)continue;
            if(!sameDay && date.Date==lastTick?.Date)continue;
            ticks.AddMajor(date.ToOADate(),date.ToString(sameDay?"T":"d",Locale));
            lastTick=date;
        }
        plot.Plot.Axes.Bottom.TickGenerator=ticks;
        plot.Plot.Axes.Left.Label.Text=titles[metric];
        plot.Plot.Axes.AutoScale();
        return Column(Select(titles,metric,i=>{metric=i;RenderPage();}),plot);
    }

    private Control WearPanel()
    {
        var rows=Column(Label(T("wearHistory"),18,Ink,true),TrendChart(),Label(T("wearColumns"),13,Sub));
        foreach(var item in (vm.BatteryReport?.History??vm.Trend).OrderByDescending(x=>x.At))
            rows.Children.Add(Label($"{item.At.ToLocalTime().ToString("g",Locale)}    {item.Odometer??"—"}    {F(item.Health)} %    {F(item.Estimate)} %    {F(item.CapacityAh)} {Unit("Ah")}    {F(item.EnergyKwh)} {Unit("kWh")}    {F(item.Cycles,"0.#")}    {F(item.SpreadMv)} {Unit("mV")}    {F(item.SupplyV)} {Unit("V")}",15,Ink));
        return Box(rows);
    }

    private Control PackView(bool supply)
    {
        var main=Column();
        if(supply) main.Children.Add(ChargePanel());
        if(supply) main.Children.Add(SupplyCard());
        var actions=Row();
        if(vm.Online&&!vm.Working) actions.Children.Add(Command("readBattery",vm.BatteryCommand,primary:true));
        if(vm.Operation=="readBattery") actions.Children.Add(Command("cancel",vm.BatteryCancelCommand));
        if(!supply && vm.Trend.Count>0)
            actions.Children.Add(ActionButton(T("wearHistory"),()=>{historyVisible=!historyVisible;RenderPage();}));
        if(!supply && !vm.Working) actions.Children.Add(Select([T("profile"),"NCM","LFP"],vm.Chemistry switch {"NCM"=>1,"LFP"=>2,_=>0},
            i=>{vm.Chemistry=i switch{1=>"NCM",2=>"LFP",_=>null};vm.EvaluateBattery();},185));
        main.Children.Add(actions);
        if(vm.Record?.Partial==true)main.Children.Add(Label(T("partialPack"),15,Tone(Grade.Attention)));
        if(!supply && historyVisible)main.Children.Add(WearPanel());
        if(vm.Battery is not {} shot || vm.Assessment is not {} report)
        {
            main.Children.Add(Label(T("batteryEmpty"),16,Sub));
            return main;
        }
        var level=supply?report.Ratings.Single(r=>r.Key=="supply").Level:report.Overall;
        main.Children.Add(Row(Label(T(level.ToString()),23,Tone(level),true),Label(T("preliminary")+" · "+shot.At.ToLocalTime().ToString("g",Locale),14,Sub)));
        if(!supply)
        {
            if (shot.Fields.TryGetValue("cell_group_voltages",out var groups) && shot.Cells==null)
                main.Children.Add(Label(T("groups")+" · "+(groups.Status.Contains(' ')?groups.Status:T(groups.Status)),15,Tone(Grade.Attention)));
            main.Children.Add(Label($"SOC BMS   {F(shot.Number("hv_soc"))} %     {F(shot.Number("pack_voltage"))} {Unit("V")}     {F(shot.Number("pack_current"))} {Unit("A")}     {F(shot.Power)} {Unit("kW")}",19,Ink,true));
            if(shot.Cells is {} cells && shot.Range is {} limits)
            {
                main.Children.Add(Box(Column(Label($"{T("groups")} · {cells.Length}     ↓ #{limits.Lowest}  {F(limits.Min)} {Unit("V")}     ↑ #{limits.Highest}  {F(limits.Max)} {Unit("V")}     μ {F(limits.Mean)} {Unit("V")}     Δ {F(limits.Spread*1000)} {Unit("mV")}",15,Ink,true),
                    Heat(cells,report.Outliers,true),Label(T("mapHint"),13,Sub))));
                main.Children.Add(Box(Column(Label(T("histogram"),15,Ink,true),Distribution(cells))));
            }
            if(shot.Temperatures is {} temps) main.Children.Add(Box(Column(Label(T("temperatures"),15,Ink,true),Heat(temps,report.Hot,false))));
        }
        if (supply && shot.Number("dcdc")==null && shot.Number("supply_v_dd02")!=null)
        {
            foreach(var mode in new[]{0,1})
            {
                var simulated=new Dictionary<string,PackValue>(shot.Fields);
                simulated["dcdc"]=new("dcdc","","","",shot.At,"project","Value","",mode);
                var conditional=Assessment.Evaluate(vm.Data,shot with { Fields=simulated },null).Ratings.Single(r=>r.Key=="supply");
                main.Children.Add(Label($"{T("ifConverter")} {conditional.Context}   ·   {T(conditional.Level.ToString())}   {RuleText(conditional.Rule)} {Unit("V")}",14,Tone(conditional.Level)));
            }
        }
        foreach(var r in report.Ratings.Where(r=>!supply || r.Key=="supply"))
            main.Children.Add(Label($"{T(r.Key)}   {F(r.Value)} {Unit(r.Unit)}   ·   {T(r.Level.ToString())}   ·   {RuleText(r.Rule)}   {RuleText(r.Context)}",15,Tone(r.Level),true));
        if(!supply && vm.Record?.ToWear().Cycles is {} cycles) main.Children.Add(Label(T("equivalentCycles")+"  "+F(cycles,"0.#")));
        main.Children.Add(Label(T("packReadings"),18,Ink,true));
        foreach(var field in shot.Fields.Values)
        {
            if(supply!=IsSupply(field.Id)) continue;
            var row=vm.Data.Find("signals",field.Id);
            var title=row?[vm.Settings.Russian?"name_ru":"name_en"]?.ToString()??row?["name_en"]?.ToString()??T(field.Id);
            string value=field.Array!=null?string.Join(" · ",field.Array.Select(n=>F(n))):field.Text??(field.Number is {} n && row?["scale"] is {} scale?Scaled(n,(decimal)scale,Locale):F(field.Number));
            if(field.Id=="charge_state" && field.Text!=null)
                value=T(field.Text switch {"charging"=>"chargingNow","no cable"=>"noCable",
                    _ when field.Text.StartsWith("paused",StringComparison.Ordinal)=>"carPause",_=>"connectedCable"});
            if(field.Id=="charging_flag" && field.Text!=null)value=T(field.Text=="charging"?"chargingNow":"notCharging");
            if(field.Id is "hvil" or "contactors" && field.Number!=null) value=T(field.Number==1?"closedCircuit":"openCircuit");
            if(field.Id=="dcdc" && field.Number!=null) value=T(field.Number==1?"on":"off");
            if(field.Id is "charge_counter" or "discharge_counter" && field.Number!=null)
                value=F(field.Number/1000)+" "+Unit("Ah")+" · "+value;
            if(field.Status!="Value") value=T("packMissing")+" · "+(field.Status.Contains(' ')?field.Status:T(field.Status));
            var label=Label($"{title}   {value} {Unit(field.Unit)}   ·   {field.Address} {field.Did}   {field.At.ToLocalTime():HH:mm:ss}",14,Ink);
            ToolTip.SetTip(label,field.Source+" · "+T("experimental")+" · "+field.Raw);
            main.Children.Add(label);
        }
        return main;
    }
    private static bool IsSupply(string id)=>id is "dcdc" or "cem_state" or "lv_sensor" or "cem_voltage" or "supply_v_dd02" or "low_volt_rail" or "low_volt_rail_bms" or "bscm_supply_v";
}
