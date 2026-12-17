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
        if (Battery!=null) Assessment=Core.Assessment.Evaluate(Data,Battery,Chemistry??Passport?.Chemistry??(Demo?"NCM":null),Charge?.Health);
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
            await link.Refresh(token);
            if (link.Stop) {Warning=link.Moving?"driveWarning":"Stopped";return;}
            Battery=await new BatteryReader(Data,link).Capture(token,Demo);
            EvaluateBattery();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){Warning="cancelled";}
        catch(Exception ex){Error(ex);}
        finally {Finish();}
    }
}

public sealed partial class Shell
{
    private CultureInfo Locale=>CultureInfo.GetCultureInfo(vm.Settings.Russian?"ru-RU":"en-US");
    private string F(decimal? number,string format="0.###")=>number?.ToString(format,Locale)??"—";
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
        var unit=cells?" V":" °C";
        for(int i=0;i<values.Length;i++)
        {
            decimal delta=values[i]-center;
            bool alert=marked.Contains(i+1);
            var tip=$"#{i+1} · {F(values[i])}{unit} · Δ {F(delta*(cells?1000:1))}{(cells?" mV":unit)}";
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
    private Control PackView(bool supply)
    {
        var main=Column();
        if(supply) main.Children.Add(ChargePanel());
        var actions=Row();
        if(vm.Online&&!vm.Working) actions.Children.Add(Command("readBattery",vm.BatteryCommand,primary:true));
        if(vm.Operation=="readBattery") actions.Children.Add(Command("cancel",vm.BatteryCancelCommand));
        if(!supply) actions.Children.Add(Select([T("profile"),"NCM","LFP"],vm.Chemistry switch {"NCM"=>1,"LFP"=>2,_=>0},
            i=>{vm.Chemistry=i switch{1=>"NCM",2=>"LFP",_=>null};vm.EvaluateBattery();},185));
        main.Children.Add(actions);
        if(vm.Battery is not {} shot || vm.Assessment is not {} report)
        {
            main.Children.Add(Label(T("batteryEmpty"),16,Sub));
            return main;
        }
        var level=supply?report.Ratings.Single(r=>r.Key=="supply").Level:report.Overall;
        main.Children.Add(Row(Label(T(level.ToString()),23,Tone(level),true),Label(T("preliminary")+" · "+shot.At.ToLocalTime().ToString("g",Locale),14,Sub)));
        if(!supply)
        {
            main.Children.Add(Label($"SOC BMS   {F(shot.Number("hv_soc"))} %     {F(shot.Number("pack_voltage"))} V     {F(shot.Number("pack_current"))} A     {F(shot.Power)} kW",19,Ink,true));
            if(shot.Cells is {} cells && shot.Range is {} limits)
            {
                main.Children.Add(Box(Column(Label($"{T("groups")} · {cells.Length}     ↓ #{limits.Lowest}  {F(limits.Min)} V     ↑ #{limits.Highest}  {F(limits.Max)} V     μ {F(limits.Mean)} V     Δ {F(limits.Spread*1000)} mV",15,Ink,true),
                    Heat(cells,report.Outliers,true),Label(T("mapHint"),13,Sub))));
                main.Children.Add(Box(Column(Label(T("histogram"),15,Ink,true),Distribution(cells))));
            }
            if(shot.Temperatures is {} temps) main.Children.Add(Box(Column(Label(T("temperatures"),15,Ink,true),Heat(temps,report.Hot,false))));
        }
        foreach(var r in report.Ratings.Where(r=>!supply || r.Key=="supply"))
            main.Children.Add(Label($"{T(r.Key)}   {F(r.Value)} {r.Unit}   ·   {T(r.Level.ToString())}   ·   {r.Rule}   {r.Context}",15,Tone(r.Level),true));
        main.Children.Add(Label(T("packReadings"),18,Ink,true));
        foreach(var field in shot.Fields.Values)
        {
            if(supply!=IsSupply(field.Id)) continue;
            var row=vm.Data.Find("signals",field.Id);
            var title=row?[vm.Settings.Russian?"name_ru":"name_en"]?.ToString()??row?["name_en"]?.ToString()??T(field.Id);
            string value=field.Array!=null?string.Join(" · ",field.Array.Select(n=>F(n))):field.Text??F(field.Number);
            if(field.Status!="Value") value=T("packMissing")+" · "+(field.Status.Contains(' ')?field.Status:T(field.Status));
            var label=Label($"{title}   {value} {field.Unit}   ·   {field.Address} {field.Did}   {field.At.ToLocalTime():HH:mm:ss}",14,Ink);
            ToolTip.SetTip(label,field.Source+" · "+T("experimental")+" · "+field.Raw);
            main.Children.Add(label);
        }
        return main;
    }
    private static bool IsSupply(string id)=>id is "dcdc" or "cem_state" or "lv_sensor" or "cem_voltage" or "supply_v_dd02" or "low_volt_rail" or "low_volt_rail_bms" or "bscm_supply_v";
}
