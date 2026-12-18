using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public static class Privacy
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

public record AdbAudit(string Template,int Exit,int Size,string Hash);
public record Field(string Key,string Source,DateTime At,string? Value,string? Reason);
public record MultimediaReport(DateTime At,List<Field> Fields,List<Field> Events,bool Partial);

public sealed partial class AdbClient
{
    public event Action<AdbAudit>? Audited;
    public async Task<Output> ReadAsync(Request request,CancellationToken token=default)
    {
        var raw=await Read(request,token);
        return request.Kind==Query.Serial?raw with {Text="***",Error=""}:raw;
    }
}
