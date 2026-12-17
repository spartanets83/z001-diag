using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public enum Query { State,Serial,Property,Uptime,Disk,File,ExecFile,Packages,Package,Dropbox,Log,CarDump,CarValue,CarConfig }
public sealed record Request(Query Kind,string? Name=null,int? Area=null,int? Count=null,bool Detailed=false,bool Versions=false)
{
    internal string[] Build(string serial)
    {
        if(Name!=null && Kind is not (Query.Property or Query.File or Query.ExecFile or Query.Package or Query.Log or Query.CarValue or Query.CarConfig)
            || Area!=null && Kind!=Query.CarValue || Count!=null && Kind!=Query.Log ||
            Detailed && Kind is not (Query.Packages or Query.Log) || Versions && Kind!=Query.Packages)
            throw new ArgumentException(nameof(Request));
        static string Number(int value)=>value.ToString(CultureInfo.InvariantCulture);
        string[] tail=Kind switch
        {
            Query.State=>["get-state"],
            Query.Serial=>["get-serialno"],
            Query.Property=>["shell","getprop",Name!],
            Query.Uptime=>["shell","uptime"],
            Query.Disk=>["shell","df","-h"],
            Query.File or Query.ExecFile=>[Kind==Query.File?"shell":"exec-out","cat",Name!],
            Query.Packages=>["shell","pm","list","packages",..Detailed?new[]{"-f"}:[],..Versions?new[]{"--show-versioncode"}:[]],
            Query.Package=>["shell","dumpsys","package",Name!],
            Query.Dropbox=>["shell","dumpsys","dropbox","--print"],
            Query.Log=>["shell","logcat","-d",..Name==null?Array.Empty<string>():["-b",Name],
                ..Count is int count?new[]{"-t",Number(count)}:[],..Detailed?new[]{"-v","threadtime"}:[]],
            Query.CarDump=>["shell","dumpsys","car_service"],
            Query.CarValue=>["shell","cmd","car_service","get-property-value",Name!,..Area is int area?new[]{Number(area)}:[]],
            Query.CarConfig=>["shell","cmd","car_service","get-carpropertyconfig",Name!],
            _=>throw new ArgumentException(nameof(Kind))
        };
        return ["-s",serial,..tail];
    }
}

public static class AdbPolicy
{
    private static bool Match(string? value,string pattern)=>value is {Length:>0 and <=255} &&
        Regex.IsMatch(value,@"\A"+pattern+@"\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    public static bool Serial(string value)=>Match(value,@"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}") && !value.Contains("..",StringComparison.Ordinal);
    private static bool Property(string name)=>Match(name,@"[A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*") &&
        name is "ro.product.model" or "ro.build.fingerprint" or "ro.build.version.release" or
            "ro.build.version.security_patch" or "ro.build.display.id" or "ro.zeekr.os.version";
    private static bool Package(string name)=>Match(name,@"[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+") &&
        name is "com.android.systemui" or "com.android.car" or "com.android.settings" or "com.zeekr.launcher";
    private static bool Car(string id,string? area=null)=>id switch
    {
        "291504905" or "291504390" or "291504644"=>area is null or "0",
        "392168201"=>area is null or "1" or "2" or "4" or "8",
        _=>false
    };
    private static bool Log(ReadOnlySpan<string> tail)
    {
        if(tail is ["-b","main" or "system" or "crash" or "events",..])tail=tail[2..];
        if(tail is ["-t",var n,..] && Match(n,"[1-9][0-9]{0,3}") && int.Parse(n,CultureInfo.InvariantCulture)<=2000)tail=tail[2..];
        return tail is [] or ["-v","threadtime"];
    }
    public static bool Allowed(string[] args,string? selected)
    {
        if(args.Length is <2 or >11 || args.Any(a=>!Match(a,"[A-Za-z0-9_./-]{1,255}") || a.Contains("..",StringComparison.Ordinal)))return false;
        if(args is ["devices","-l"])return selected==null;
        if(args is not ["-s",var serial,..] || !Serial(serial) || serial!=selected)return false;
        return args.AsSpan(2) switch
        {
            ["get-state" or "get-serialno"] or ["shell","uptime"] or ["shell","df","-h"]=>true,
            ["shell","getprop",var name]=>Property(name),
            ["shell" or "exec-out","cat",var path]=>Match(path,@"/(?:proc/(?:meminfo|version)|sys/class/thermal/thermal_zone(?:0|[1-9][0-9]?)/(?:temp|type))"),
            ["shell","pm","list","packages",..var flags]=>flags is [] or ["-f"] or ["--show-versioncode"] or ["-f","--show-versioncode"],
            ["shell","dumpsys","package",var package]=>Package(package),
            ["shell","dumpsys","dropbox","--print"] or ["shell","dumpsys","car_service"]=>true,
            ["shell","logcat","-d",..var tail]=>Log(tail),
            ["shell","cmd","car_service","get-property-value" or "get-carpropertyconfig",var id]=>Car(id),
            ["shell","cmd","car_service","get-property-value",var id,var area]=>Car(id,area),
            _=>false
        };
    }
}
