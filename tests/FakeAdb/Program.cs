using System.Formats.Tar;
using System.Text;
using System.Text.Json;

string FileAt(string name)=>Path.Combine(AppContext.BaseDirectory,name);
File.AppendAllText(FileAt("argv.jsonl"),JsonSerializer.Serialize(args)+"\n");
if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("ANDROID_",StringComparison.OrdinalIgnoreCase) || k.StartsWith("ADB_",StringComparison.OrdinalIgnoreCase)))return 27;
string scenario=File.Exists(FileAt("mode"))?File.ReadAllText(FileAt("mode")):"normal";
if(scenario=="hang")await Task.Delay(60000);
if(scenario=="overflow"){Console.Write(new string('X',300000));return 0;}
if(scenario=="error"){Console.Error.WriteLine("access denied");return 1;}
if(args is ["devices","-l"])
{
    Console.WriteLine("List of devices attached");
    Console.WriteLine(scenario switch {
        "empty"=>"","unauthorized"=>"TEST1 unauthorized","offline"=>"TEST1 offline",
        _=>"TEST1 device model:Phone\nTEST2 device model:DHU\nTEST3 unauthorized"
    });
    return 0;
}
if(args is not ["-s","TEST1" or "TEST2",..] || scenario=="lost"){Console.Error.WriteLine("device offline");return 1;}
string key=string.Join(" ",args.Skip(2));
if(scenario=="split")
{
    string value=File.ReadAllText(FileAt("secret"));
    foreach(var stream in new[]{Console.Out,Console.Error})
    {
        stream.Write(new string(' ',4093)+value[..3]);stream.Flush();
        await Task.Delay(5);stream.WriteLine(value[3..]);
    }
    return 0;
}
if(File.Exists(FileAt("responses.json")))
{
    var custom=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(FileAt("responses.json")))!;
    if(custom.TryGetValue(key,out var response)){Console.Write(response);return 0;}
}
const string Quiet=" 2>/dev/null";
string root=File.Exists(FileAt("root"))?File.ReadAllText(FileAt("root")):"";
bool isRoot=root=="adbd";
foreach(string su in new[]{"su 0 ","su -c "})
    if(key.StartsWith("shell "+su,StringComparison.Ordinal) || key.StartsWith("exec-out "+su,StringComparison.Ordinal))
    {
        if(root+" "!=su){Console.Error.WriteLine(root==""?"/system/bin/sh: su: inaccessible or not found":"su: invalid uid/gid");return 127;}
        isRoot=true;
        key=key.Replace(su,"",StringComparison.Ordinal);
    }
// Binary copies: tar streams with one file in them, partition images as long as /proc/partitions says. Without the redirection
// the messages of the device command would get into the stream, as on a real device.
if(key.StartsWith("exec-out ",StringComparison.Ordinal))
{
    using var output=Console.OpenStandardOutput();
    if(!key.EndsWith(Quiet,StringComparison.Ordinal) && key.StartsWith("exec-out tar",StringComparison.Ordinal))output.Write("tar: removing leading '/' from member names\n"u8);
    else if(key.EndsWith(Quiet,StringComparison.Ordinal))key=key[..^Quiet.Length];
    if(key.StartsWith("exec-out tar -cf - ",StringComparison.Ordinal))
    {
        string tree=key["exec-out tar -cf - ".Length..];
        bool closed=!isRoot && (tree.StartsWith("/data/",StringComparison.Ordinal) || tree is "/metadata/" or "/mnt/vendor/");
        if(closed){output.Write(new byte[1024]);return 0;}
        using var tar=new TarWriter(output,TarEntryFormat.Ustar,true);
        tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile,tree.Trim('/')+"/file.txt"){DataStream=new MemoryStream(Encoding.UTF8.GetBytes("FILE OF "+tree))});
        return 0;
    }
    if(key.StartsWith("exec-out cat /dev/block/",StringComparison.Ordinal))
    {
        if(isRoot)output.Write(Encoding.UTF8.GetBytes(key["exec-out cat ".Length..].PadRight(key.EndsWith("super",StringComparison.Ordinal)?8192:4096,'.')));
        return 0;
    }
}
if(key=="shell ls -1p /")Console.Error.WriteLine("ls: //init.rc: Permission denied");
if(!isRoot && (key.StartsWith("shell ls -1p /data/",StringComparison.Ordinal) || key.StartsWith("shell ls -l /dev/",StringComparison.Ordinal) ||
    key=="shell cat /proc/partitions")){Console.Error.WriteLine("Permission denied");return 1;}
Console.WriteLine(key switch {
    "shell id"=>isRoot?"uid=0(root) gid=0(root) groups=0(root) context=u:r:su:s0":"uid=2000(shell) gid=2000(shell) groups=2000(shell) context=u:r:shell:s0",
    "shell ls -1p /"=>"acct/\napex/\nbin\ndata/\ndata_mirror/\ndev/\ninit\nlost+found/\nmetadata/\nmnt/\nproc/\nproduct/\nsdcard\nstorage/\nsys/\nsystem/\nvendor/",
    "shell ls -1p /data/"=>"app/\nbad;reboot/\ndata/\nlost+found/\nmedia/\nmisc/\nper_boot\nuser/\nuser_de/",
    "shell ls -1p /data/user/"=>"0/\n10/",
    "shell cat /proc/mounts"=>"/dev/block/dm-3 / ext4 ro 0 0\n/dev/block/dm-9 /data f2fs rw 0 0",
    "shell cat /proc/partitions"=>"major minor  #blocks  name\n\n   8        0  999999 sda\n   8        1       4 sda1\n   8       12       8 sda12\n   8       13  900000 sda13",
    "shell ls -l /dev/block/by-name/"=>"total 0\nlrwxrwxrwx 1 root root 16 1970-01-05 12:00 boot_a -> /dev/block/sda1\n"+
        "lrwxrwxrwx 1 root root 15 1970-01-05 12:00 sda -> /dev/block/sda\nlrwxrwxrwx 1 root root 16 1970-01-05 12:00 super -> /dev/block/sda12\n"+
        "lrwxrwxrwx 1 root root 16 1970-01-05 12:00 userdata -> /dev/block/sda13",
    "get-state"=>"device","get-serialno"=>args[1],
    "shell getprop ro.product.model"=>"DHU 001",
    "shell getprop ro.build.fingerprint"=>"test/sea/dhu:12/TEST/6:user/test-keys",
    "shell getprop ro.build.version.release"=>"12",
    "shell getprop ro.build.version.security_patch"=>"2025-02-01",
    "shell getprop ro.zeekr.os.version"=>"ZEEKR OS 6.0",
    "shell uptime"=>"up 2 days, 04:30",
    "shell df -h"=>"Filesystem Size Used Avail Use% Mounted on\n/dev/block/test 64G 21G 43G 33% /data",
    "shell cat /proc/meminfo"=>"MemTotal: 8192000 kB\nMemAvailable: 4200000 kB",
    "shell cat /proc/version"=>"Linux version 5.10-test",
    "shell cat /sys/class/thermal/thermal_zone0/type"=>"cpu",
    "shell cat /sys/class/thermal/thermal_zone0/temp"=>"45500",
    "shell pm list packages --show-versioncode"=>"package:com.android.car versionCode:123",
    "shell dumpsys package com.android.car"=>"versionName=6.0",
    "shell dumpsys dropbox --print"=>"2026-12-17 10:00:00 system_app_anr",
    "shell dumpsys car_service"=>"CarPropertyService",
    "shell cmd car_service get-property-value 291504905 0"=>"value=60000",
    "shell cmd car_service get-property-value 291504390 0"=>"value=100000",
    "shell cmd car_service get-property-value 291504644 0"=>"value=12345",
    "shell getprop"=>"[ro.product.model]: [DHU 001]\n[ro.build.version.release]: [12]",
    "shell settings list system"=>"screen_brightness=100",
    "shell settings list secure"=>"android_id=TESTID",
    "shell settings list global"=>"adb_enabled=1",
    "shell pm list features"=>"feature:android.hardware.type.automotive",
    "shell pm list packages -f -u --show-versioncode"=>"package:/system/priv-app/CarService/CarService.apk=com.android.car versionCode:123\n"+
        "package:/data/app/~~AbC+d==/com.zeekr.test-XyZ==/base.apk=com.zeekr.test versionCode:7\npackage:/data/app/bad;reboot/base.apk=com.bad.one versionCode:1",
    "shell pm path com.android.car"=>"package:/system/priv-app/CarService/CarService.apk",
    "shell pm path com.zeekr.test"=>"package:/data/app/~~AbC+d==/com.zeekr.test-XyZ==/base.apk\npackage:/data/app/~~AbC+d==/com.zeekr.test-XyZ==/split_config.ru.apk",
    "shell dumpsys"=>"DUMP OF SERVICE activity:",
    "shell cmd car_service get-carpropertyconfig"=>"CarPropertyConfig{mPropertyId=291504905}",
    "shell cat /proc/cpuinfo"=>"processor : 0",
    _ when key.StartsWith("exec-out cat /",StringComparison.Ordinal)=>"PK APK "+key[13..],
    _ when key.StartsWith("shell logcat",StringComparison.Ordinal)=>DateTime.Now.ToString("MM-dd HH:mm:ss.fff")+"  432  789 E TestApp: synthetic error",
    _=>""
});
return 0;
