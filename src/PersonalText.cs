using System.Text.RegularExpressions;

namespace Z001Diag;

internal static class PersonalText
{
    private static readonly Regex Secrets=new(
        """(?i)(?:\b(?:lat(?:itude)?|lon(?:gitude)?|lng|alt)\s*[:=]\s*[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+)(?:e[+-]?\d+)?|\b(?:ssid|bssid|imei|iccid|vin|serial(?:no|number)?|(?:bluetooth|bt|account|user)?_?name|account|email)\s*[:=]\s*[^\r\n]*|[\w.+%-]+@[\w.-]+\.[a-z]{2,}|(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}|(?:\+7|8)[ ()-]*9(?:[ ()-]*\d){9}|\+86[ ()-]*1(?:[ ()-]*\d){10}|[-+]?\d{1,2}\.\d{3,}\s*,\s*[-+]?\d{1,3}\.\d{3,}|\d{15,}|[A-HJ-NPR-Z0-9]{17})""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(1));
    public static string Mask(string input)
    {
        try {return Secrets.Replace(input,"***");}
        catch(RegexMatchTimeoutException){return "***";}
    }
}
