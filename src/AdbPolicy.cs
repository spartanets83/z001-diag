using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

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
        if(tail is ["-b","all"])return true;
        if(tail is ["-b","main" or "system" or "crash" or "events",..])tail=tail[2..];
        if(tail is ["-t",var n,..] && Match(n,"[1-9][0-9]{0,3}") && int.Parse(n,CultureInfo.InvariantCulture)<=2000)tail=tail[2..];
        return tail is [] or ["-v","threadtime"];
    }
    // Stage 7: the full DHU backup copies every installed APK. Paths under /data/app carry '~', '=' and '+'
    // (base64 names) and APEX paths '@'; none of them is special to the device shell in the middle of a word.
    public static bool Apk(string path)=>Match(path,@"/(?:system|system_ext|product|vendor|odm|data/app|apex)/[A-Za-z0-9._+=~@/-]{1,230}\.apk") &&
        !path.Contains("..",StringComparison.Ordinal) && !path.Contains("//",StringComparison.Ordinal);
    // Backup of the DHU file systems (tar to stdout), partition images (cat to stdout) and the lists they need. Root is used
    // only when the device already gives it: adbd runs as root, or su is installed. The program never enables root itself.
    public const string Quiet="2>/dev/null";
    public static bool Tree(string path)=>Match(path,@"/(?:[A-Za-z0-9_][A-Za-z0-9._-]*/){1,4}") && !path.Contains("..",StringComparison.Ordinal) &&
        path!="/data/" && !Virtual(path.Split('/')[1]);
    // Kernel and mirror file systems: reading them as files is useless or not safe.
    public static bool Virtual(string name)=>name is "proc" or "sys" or "dev" or "config" or "acct" or "d" or "debug_ramdisk" or
        "apex" or "bootstrap-apex" or "data_mirror";
    public const string BlockNames="/dev/block/by-name/",BootNames="/dev/block/bootdevice/by-name/";
    public static bool Block(string path)=>Match(path,@"/dev/block/(?:(?:bootdevice/)?by-name/)?[A-Za-z0-9_][A-Za-z0-9._-]{0,63}") &&
        !path.Contains("..",StringComparison.Ordinal) && !path.EndsWith("/by-name",StringComparison.Ordinal);
    private static bool Copy(ReadOnlySpan<string> tail)
    {
        if(tail is not ["shell" or "exec-out",..])return false;
        bool stream=tail[0]=="exec-out";
        tail=tail[1..];
        if(tail is ["su","0" or "-c",..])tail=tail[2..];
        return stream?tail switch
        {
            ["cat",var file,Quiet]=>Block(file) || Apk(file),
            ["tar","-cf","-",var tree,Quiet]=>Tree(tree),
            _=>false
        }:tail is ["id"] or ["cat","/proc/mounts" or "/proc/partitions"] or ["ls","-l",BlockNames or BootNames] or
            ["ls","-1p","/" or "/data/" or "/data/user/"];
    }
    private static bool AnyPackage(string name)=>Match(name,@"[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+");
    public static bool Allowed(string[] args,string? selected)
    {
        if(args is ["-s",var owner,"exec-out","cat",var apk] && Serial(owner) && owner==selected && Apk(apk))return true;
        if(args is ["-s",var device,_,..] && Serial(device) && device==selected && Copy(args.AsSpan(2)))return true;
        if(args.Length is <2 or >11 || args.Any(a=>!Match(a,"[A-Za-z0-9_./-]{1,255}") || a.Contains("..",StringComparison.Ordinal)))return false;
        if(args is ["devices","-l"])return selected==null;
        if(args is not ["-s",var serial,..] || !Serial(serial) || serial!=selected)return false;
        return args.AsSpan(2) switch
        {
            ["get-state" or "get-serialno"] or ["shell","uptime"] or ["shell","df","-h"]=>true,
            // Full backup, read only: all properties, settings, features, package paths, all dumps, all logs, user storage as tar.
            ["shell","getprop"] or ["shell","pm","list","features"] or ["shell","dumpsys"] or
                ["shell","cmd","car_service","get-carpropertyconfig"] or ["exec-out","tar","-cf","-","/sdcard/"]=>true,
            ["shell","settings","list","system" or "secure" or "global"]=>true,
            ["shell","pm","path",var owned]=>AnyPackage(owned),
            ["shell","getprop",var name]=>Property(name),
            ["shell" or "exec-out","cat",var path]=>Match(path,@"/(?:proc/(?:meminfo|version|cpuinfo)|sys/class/thermal/thermal_zone(?:0|[1-9][0-9]?)/(?:temp|type))"),
            ["shell","pm","list","packages",..var flags]=>flags is [] or ["-f"] or ["--show-versioncode"] or ["-f","--show-versioncode"] or ["-f","-u","--show-versioncode"],
            ["shell","dumpsys","package",var package]=>Package(package),
            ["shell","dumpsys","dropbox","--print"] or ["shell","dumpsys","car_service"]=>true,
            ["shell","logcat","-d",..var tail]=>Log(tail),
            ["shell","cmd","car_service","get-property-value" or "get-carpropertyconfig",var id]=>Car(id),
            ["shell","cmd","car_service","get-property-value",var id,var area]=>Car(id,area),
            _=>false
        };
    }
}
