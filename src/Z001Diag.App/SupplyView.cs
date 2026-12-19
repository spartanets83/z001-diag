using Avalonia.Controls;
using Z001Diag.Core;

namespace Z001Diag.App;

// Stage 7: the 12 V battery — voltages from every module that reports them, rest or charging, history and a DID search
// for the 12 V battery sensor 0x1B61 (state of charge, wear and rest current are not known yet).
public sealed partial class Shell
{
    internal const string SupplyRanges="4000-40FF, 4800-49FF, DA00-DAFF, DD00-DD1F";

    private void SupplyResearch()
    {
        address="1B61";neighbor="";ranges=SupplyRanges;
        Navigate(9);
    }

    private Control SupplyCard()
    {
        var card=Column(Label(T("supplyTitle"),18,Ink,true));
        var shot=vm.Battery;
        (string Key,decimal? Value)[] sources=[("supply_v_dd02",shot?.Number("supply_v_dd02")),("cem_voltage",shot?.Number("cem_voltage")),
            ("lv_sensor",shot?.Number("lv_sensor")),("low_volt_rail",shot?.Number("low_volt_rail"))];
        var known=sources.Where(s=>s.Value!=null).ToArray();
        if(known.Length==0) card.Children.Add(Label(T("batteryEmpty"),14,Sub));
        else
        {
            card.Children.Add(Label(string.Join("   ·   ",known.Select(s=>$"{T("supply_"+s.Key)} {F(s.Value)} {Unit("V")}")),15,Ink));
            decimal high=known.Max(s=>s.Value!.Value);
            if(high>=Watch.RestVolts) card.Children.Add(Label(T("supplyCharging"),15,Accent,true));
            else
            {
                var level=high>=12.6m?Grade.Normal:high>=12.4m?Grade.Attention:Grade.Poor;
                card.Children.Add(Label($"{T(level.ToString())}   ·   {T("supplyRest_"+level)}",15,Tone(level),true));
            }
        }
        var history=vm.Trend.Where(w=>w.SupplyV!=null).OrderBy(w=>w.At).ToList();
        if(history.Count>1)
            card.Children.Add(Label($"{T("supplyHistory")}   "+string.Join("   ",history.TakeLast(8).Select(w=>$"{w.At.ToLocalTime().ToString("d",Locale)} {F(w.SupplyV)}")),13,Sub));
        card.Children.Add(Label(T("supplyUnknown"),13,Sub));
        if(vm.Online && !vm.Working) card.Children.Add(ActionButton(T("supplyScan"),SupplyResearch));
        return Box(card);
    }
}
