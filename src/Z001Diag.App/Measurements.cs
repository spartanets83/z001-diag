using System.Globalization;

namespace Z001Diag.App;

public sealed partial class Shell
{
    private CultureInfo Locale=>CultureInfo.GetCultureInfo(vm.Settings.Russian?"ru-RU":"en-US");
    private string F(decimal? number,string format="0.###")=>number?.ToString(format,Locale)??"—";
    internal static string Scaled(decimal value,decimal scale,CultureInfo locale)
    {
        var places=Math.Min(8,(int)decimal.Abs(scale).Scale);
        return value.ToString(places==0?"0":"0."+new string('#',places),locale);
    }
    internal string Unit(string? symbol)
    {
        var key=symbol?.Trim()??"";
        return key switch
        {
            "kPa"=>T("unitKpa"),"C" or "°C"=>"°C",
            "km/h"=>T("speed"),"km"=>T("km"),"V"=>T("volts"),"s"=>T("secondUnit"),
            "Ω/V"=>T("unitOhmVolt"),"mΩ"=>T("unitMilliOhm"),"kΩ"=>T("unitKiloOhm"),
            "m/s"=>T("unitMs"),"m/s2"=>T("unitMsTwo"),
            "A" or "kW" or "mV" or "Ah" or "kWh" or "mAh" or "Wh" or "W" or "Hz" or "rpm"=>T("unit"+key),
            _=>key
        };
    }
    private string RuleText(string text)=>text.Replace(" A"," "+Unit("A"),StringComparison.Ordinal)
        .Replace(".",Locale.NumberFormat.NumberDecimalSeparator,StringComparison.Ordinal);
}
