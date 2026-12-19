using System.Globalization;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using ScottPlot.Avalonia;
using Z001Diag.Core;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    internal List<ChargePoint> Points=[];
    internal ChargeResult? Charge;
    internal Nominal? Plate;
    internal Guid ChargeId;
    internal Nominal? Reference()
    {
        if(Plate?.Unit=="Ah")return Plate;
        if(Demo)return Plate?? new((decimal)Data.Get("charging",Simulation)["nominal_ah"]!,"Ah","full","sim");
        var packs=Data.Rows("packs").Where(p=>Passport?.Year is int year &&
            p["years"]!.AsArray().Any(y=>(int)y! == year) && (int?)p["nominal_kwh"]==Passport.Capacity &&
            (Chemistry??Passport.Chemistry)==p["chemistry"]!.ToString()).ToList();
        if (packs.Count!=1) return Plate;
        var pack=packs[0];
        return pack["rated_ah"] is {} ah?new((decimal)ah,"Ah","unknown",pack["id"]!.ToString()):
            Plate??new((decimal)pack["nominal_kwh"]!,"kWh","unknown",pack["id"]!.ToString());
    }
    internal void Calculate()
    {
        Charge=Points.Count>0?ChargeAnalysis.Calculate(Data,Points,Reference(),Battery,EffectiveChemistry):null;
        EvaluateBattery();
        Changed?.Invoke();
    }
    [RelayCommand(IncludeCancelCommand=true)]
    private async Task RecordChargeAsync(CancellationToken token)
    {
        if (Working || Link is not {} link || Session is not {} db) return;
        Working=true;
        Operation="recordCharge";
        Warning="";
        Changed?.Invoke();
        FaultCheck? before=null;
        try
        {
            await link.Refresh(token);
            await link.EnsureStationary(token);
            before=await Snapshot(token);
            var reader=new BatteryReader(Data,link);
            Battery=await reader.Capture(token,Demo);
            bool Silent(BatterySnapshot shot)=>ChargeAnalysis.Channels.All(id=>shot.Fields.GetValueOrDefault(id)?.Status!="Value");
            // Stage 7 note 10: do not record from a module that is absent in this connection.
            if(ChargeAnalysis.Channels.All(id=>Battery.Fields.GetValueOrDefault(id)?.Status=="absent"))
                throw new InvalidOperationException(LivePoll.Absent);
            int silent=0;
            // Cell SOC and the Ah counters are read too: the BMS capacity comes out of a charge as well (stage 7).
            var Channels=ChargeAnalysis.Channels.Union(BatteryHealth.Channels).ToHashSet();
            CapacityPoints=[];
            Charge=null;
            Points=[];
            ChargeId=Guid.NewGuid();
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while(timer.Elapsed<TimeSpan.FromHours(8))
            {
                await link.Refresh(token);
                await link.EnsureStationary(token);
                var shot=await reader.Capture(token,Demo,only:Channels);
                await link.EnsureStationary(token);
                if(BatteryHealth.Point(shot) is {} capacityPoint)
                {
                    CapacityPoints.Add(capacityPoint);
                    Capacity=BatteryHealth.Estimate(CapacityPoints,NominalAh())??Capacity;
                }
                silent=Silent(shot)?silent+1:0;
                if(silent>=LivePoll.SilentLimit) throw new InvalidOperationException(LivePoll.NoAnswer);
                var point=ChargePoint.From(shot);
                Points.Add(point);
                db.AppendCharge(ChargeId,point);
                if(Points.Count%5==1) Calculate();
                await Task.Delay(1800,token);
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex){Error(ex);}
        finally
        {
            try{Calculate();await After(before);}
            catch(Exception ex){Error(ex);}
            Finish();
        }
    }
}

public sealed partial class Shell
{
    private int chargeAxis;
    private bool chargeTime;
    private Control ChargePanel()
    {
        var area=Column();
        var reference=vm.Reference();
        var value=new TextBox{Width=100,Text=reference?.Value.ToString(Locale),PlaceholderText=T("nominal")};
        int unit=reference?.Unit=="kWh"?1:0;
        int basis=reference?.Basis switch {"full"=>1,"usable"=>2,_=>0};
        var controls=Row(value,Select([Unit("Ah"),Unit("kWh")],unit,i=>unit=i,90),
            Select(T("basis").Split(';'),basis,i=>basis=i,175),ActionButton(T("usePlate"),()=>{
                if(decimal.TryParse(value.Text?.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal n) &&
                    n is >0 and <=10000) vm.Plate=new(n,unit==0?"Ah":"kWh",new[]{"unknown","full","usable"}[basis],"user");
                else vm.Plate=null;
                vm.Calculate();
            }));
        if(vm.Online&&!vm.Working) controls.Children.Add(Command("recordCharge",vm.RecordChargeCommand,primary:true));
        if(vm.Operation=="recordCharge") controls.Children.Add(Command("cancel",vm.RecordChargeCancelCommand));
        area.Children.Add(controls);
        if(vm.Charge is not {} result || vm.Points.Count==0)
        {
            area.Children.Add(Label(T("chargeHelp"),14,Sub));
            return Box(area);
        }
        var source=result.Reference;
        area.Children.Add(Label($"ΔSOC {result.SocSource}   {F(result.Delta)} %    ·    {T("nominal")}   {F(source?.Value)} {Unit(source?.Unit)}   "+
            (source==null?T("unknown"):T("basis").Split(';')[source.Basis switch {"full"=>1,"usable"=>2,_=>0}]+" · "+
            (source.Source is "user" or "sim"?T("origin"+source.Source):source.Source)),14,Sub));
        if(result.Reason is string reason) area.Children.Add(Label(T(reason),16,Tone(Grade.Attention),true));
        else
        {
            area.Children.Add(Label($"{T("ampCounter")}   {F(result.CounterAh)} {Unit("Ah")}   ·   ∫I   {F(result.IntegratedAh)} ± {F(result.ErrorAh)} {Unit("Ah")}   ·   ∫UI   {F(result.EnergyKwh)} ± {F(result.ErrorKwh)} {Unit("kWh")}",16,Ink,true));
            if(result.Estimate is {} e)
            {
                area.Children.Add(Label($"{T("ratedEstimate")} · {e.Chemistry} {F(e.MinV,"0.##")}–{F(e.MaxV,"0.##")} {Unit("V")} · {(e.Source=="project-ncm-assumption"?T("ncmAssumption"):e.Source)}",13,Sub));
                area.Children.Add(Label($"{F(e.Kwh)} × 1000 / ({e.Groups} × {F(e.MidV,"0.###")}) = {F(e.Ah,"0.##")} {Unit("Ah")}",14,Ink));
            }
            area.Children.Add(Label(result.Inconsistent?T("ratingConflict"):result.Health==null?T("needAh"):
                $"SOH   {F(result.Health,"0.##")} %   [{F(result.Lower,"0.##")}–{F(result.Upper,"0.##")}] %   ·   {T("preliminary")}",16,Accent,true));
            if(result.EnergyKwh!=null)
                area.Children.Add(Label($"SOC BMS {F(result.StartSoc)}–{F(result.EndSoc)} % · Ī {F(result.MeanCurrent)} {Unit("A")} · {T("energyHint")}",13,Sub));
        }
        if(vm.Points.Any(p=>p.Volts==null)) area.Children.Add(Label(T("chargeNoVoltage"),14,Sub));
        if(vm.Points.LastOrDefault(p=>p.Missing!=null) is {} missing)
            area.Children.Add(Label($"{missing.At.ToLocalTime():HH:mm:ss} · {missing.Missing}",13,Sub));
        var pilot=vm.Points.LastOrDefault(p=>p.Pilot>0)?.Pilot;
        area.Children.Add(Label($"{T("chargeMode")}  {(pilot==null?T("unknown"):pilot==(decimal)vm.Data.Get("thresholds","integration")["definition"]!["pilot_dc_percent"]!?"DC":"AC")}   ·   {T("pilotHint")}",13,Sub));
        area.Children.Add(Label($"{T("internalR")}   {F(result.Resistance)} {Unit("mΩ")}",13,Sub));
        if(ChargeSummary.From(vm.Points) is {} sum)
            area.Children.Add(Label($"{T("chargeDuration")} {sum.Duration:hh\\:mm\\:ss}   ·   {F(sum.EnergyKwh)} {Unit("kWh")}   ·   {T("chargePeak")} {F(sum.PeakKw,"0.#")} / {T("chargeMean")} {F(sum.MeanKw,"0.#")} {Unit("kW")}   ·   SOC {F(sum.StartSoc,"0.#")} → {F(sum.EndSoc,"0.#")} %   ·   {F(sum.SocPerMinute,"0.###")} %/{T("minute")}   ·   {T("chargeLimit")} {F(sum.LimitKw,"0.#")} {Unit("kW")}",15,Ink,true));
        if(vm.Capacity is {} capacity && vm.CapacityPoints.Count>0)
            area.Children.Add(Label($"{T("capacityBms")}   {F(capacity.Ah,"0.#")} ± {F(capacity.Error,"0.#")} {Unit("Ah")}   ·   SOH {F(capacity.Health,"0.#")} %   ·   ΔSOC {F(capacity.DeltaSoc,"0.###")} %",14,Accent,true));
        var titles=T("chargeAxes").Split(';');
        area.Children.Add(Row(Select(titles,chargeAxis,i=>{chargeAxis=i;RenderPage();},295),
            Select([T("socAxis"),T("timeAxis")],chargeTime?1:0,i=>{chargeTime=i==1;RenderPage();},180)));
        var plot=new AvaPlot{Height=210};
        var samples=vm.Points.ToArray();
        double[] x=chargeTime?samples.Select(p=>(p.At-samples[0].At).TotalMinutes).ToArray():
            samples.Select(p=>p.Soc is {} soc?(double)soc:double.NaN).ToArray();
        double[] y=samples.Select(p=>(chargeAxis switch{1=>p.Current,2=>p.Volts,3=>p.High,4=>p.Limit,5=>p.Low,_=>p.Power}) is {} v?(double)v:double.NaN).ToArray();
        if(y.All(double.IsNaN)) {area.Children.Add(Label(T("packMissing")));return Box(area);}
        plot.Plot.Add.Scatter(x,y);
        string Tick(double value)=>value.ToString("0.##",Locale);
        plot.Plot.Axes.Bottom.TickGenerator=new ScottPlot.TickGenerators.NumericAutomatic{LabelFormatter=Tick};
        plot.Plot.Axes.Left.TickGenerator=new ScottPlot.TickGenerators.NumericAutomatic{LabelFormatter=Tick};
        plot.Plot.Axes.Bottom.Label.Text=T(chargeTime?"timeAxis":"socAxis");
        plot.Plot.Axes.Left.Label.Text=titles[chargeAxis];
        area.Children.Add(plot);
        foreach(var gap in result.Pauses)
            area.Children.Add(Label($"{gap.At.ToLocalTime():HH:mm:ss}   {F(gap.Seconds)} {T("secondUnit")} · {T(gap.Cause)}",14,Sub));
        return Box(area);
    }
}
