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
Console.WriteLine(key switch {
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
    "exec-out tar -cf - /sdcard/"=>"sdcard/DCIM/ TAR",
    _ when key.StartsWith("exec-out cat /",StringComparison.Ordinal)=>"PK APK "+key[13..],
    _ when key.StartsWith("shell logcat",StringComparison.Ordinal)=>DateTime.Now.ToString("MM-dd HH:mm:ss.fff")+"  432  789 E TestApp: synthetic error",
    _=>""
});
return 0;
