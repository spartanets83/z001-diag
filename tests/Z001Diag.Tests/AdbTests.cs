using Z001Diag.Adb;

namespace Z001Diag.Tests;

public class AdbTests
{
    [Fact]
    public void ClosedTemplates()
    {
        Request[] valid=[new(Query.State),new(Query.Serial),new(Query.Property,"ro.product.model"),
            new(Query.Uptime),new(Query.Disk),new(Query.File,"/proc/version"),new(Query.ExecFile,"/sys/class/thermal/thermal_zone99/temp"),
            new(Query.Packages,Detailed:true,Versions:true),new(Query.Package,"com.android.car"),new(Query.Dropbox),
            new(Query.Log,"crash",Count:2000,Detailed:true),new(Query.CarDump),new(Query.CarConfig,"291504905"),
            new(Query.CarValue,"392168201",4),new(Query.CarValue,"291504390"),new(Query.AllProperties),new(Query.Settings,"secure"),
            new(Query.Features),new(Query.PackagePath,"com.zeekr.launcher"),new(Query.AllDumps),new(Query.CarConfigs),new(Query.AllLogs),
            new(Query.AllPackages),new(Query.Apk,"/system/priv-app/CarService/CarService.apk"),new(Query.Storage),new(Query.File,"/proc/cpuinfo")];
        foreach(var request in valid)
        {
            var args=request.Build("TEST");
            Assert.True(AdbPolicy.Allowed(args,"TEST"),request.ToString());
            Assert.False(AdbPolicy.Allowed(args,"OTHER"));
            Assert.False(AdbPolicy.Allowed([..args,"--extra"],"TEST"));
            foreach(string bad in new[]{"","-x","..","é","\n","\0","x y","x;y","x|y","x&y","x>y","x<y","$x","(x)","x\\y","x'","x\"","x`"})
            {
                Assert.False(AdbPolicy.Allowed(request.Build(bad),bad));
                Assert.False(AdbPolicy.Allowed([..args[..^1],bad],"TEST"));
            }
        }
        Assert.Throws<ArgumentException>(()=>new Request(Query.State,"x").Build("TEST"));
        // Full backup: APK paths may carry ~ = + @, but never shell syntax, a parent step or a path outside the APK folders.
        Assert.True(AdbPolicy.Allowed(new Request(Query.Apk,"/data/app/~~AbC+d==/com.zeekr.test-XyZ==/base.apk").Build("TEST"),"TEST"));
        Assert.True(AdbPolicy.Allowed(new Request(Query.Apk,"/apex/com.android.permission/priv-app/Permission@1/Permission.apk").Build("TEST"),"TEST"));
        foreach(string bad in new[]{"/data/app/x;reboot/base.apk","/data/app/../x.apk","/sdcard/x.apk","/data/app/x y.apk","/data/app/$(id).apk",
            "/data/app/x`id`.apk","/data/app/x|y.apk","/data/app/x.apk.txt","/data/data/com.x/base.apk","/system//x.apk","system/app/x.apk"})
            Assert.False(AdbPolicy.Allowed(new Request(Query.Apk,bad).Build("TEST"),"TEST"),bad);
        Assert.False(AdbPolicy.Allowed(new Request(Query.Apk,"/system/app/x.apk").Build("TEST"),"OTHER"));
        foreach(string[] tail in new[]{new[]{"exec-out","tar","-cf","-","/data/"},new[]{"exec-out","tar","-xf","-","/sdcard/"},
            new[]{"shell","settings","put","global","adb_enabled","0"},new[]{"shell","pm","path","com.x;reboot"},new[]{"backup","-all"},
            new[]{"shell","pm","list","packages","-u"},new[]{"pull","/sdcard/","x"}})
            Assert.False(AdbPolicy.Allowed(["-s","TEST",..tail],"TEST"),string.Join(" ",tail));
        Assert.False(AdbPolicy.Allowed(new Request(Query.Log,Count:2001).Build("TEST"),"TEST"));
        Assert.False(AdbPolicy.Allowed(new Request(Query.CarValue,"291504905",1).Build("TEST"),"TEST"));
    }

    [Fact]
    public async Task ExternalExecutable()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(root.FullName,"test executable");
            var client=new AdbClient(path);
            Assert.Equal(Outcome.Missing,(await client.DiscoverAsync(TestContext.Current.CancellationToken)).Status);
            Assert.Equal(Outcome.Denied,(await client.Read(new(Query.State),TestContext.Current.CancellationToken)).Status);
            if(OperatingSystem.IsWindows())return;
            File.WriteAllText(path,"""
                #!/usr/bin/python3
                import sys,os,time
                args=sys.argv[1:]
                assert not any(k.startswith(('ADB_', 'ANDROID_')) for k in os.environ)
                if args==['devices','-l']: print('D1 device\nD2 offline\nD3 unauthorized')
                elif 'df' in args: sys.stderr.write('X'*300000)
                elif 'uptime' in args: time.sleep(10)
                elif 'get-state' in args: print('device')
                elif 'get-serialno' in args: sys.exit('offline')
                else: sys.exit(1)
                """);
            File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserExecute);
            var list=await client.DiscoverAsync(TestContext.Current.CancellationToken);
            Assert.Equal(3,list.Devices.Count);
            Assert.False(client.Select("D2"));
            Assert.True(client.Select("D1"));
            Assert.Equal("device",(await client.Read(new(Query.State),TestContext.Current.CancellationToken)).Text.Trim());
            Assert.Equal(Outcome.Denied,(await client.Read(new(Query.Property,"unknown"),TestContext.Current.CancellationToken)).Status);
            Assert.Equal(Outcome.Limit,(await client.Read(new(Query.Disk),TestContext.Current.CancellationToken)).Status);
            using var stop=new CancellationTokenSource(200);
            Assert.Equal(Outcome.Cancelled,(await client.Read(new(Query.Uptime),stop.Token)).Status);
            Assert.Equal(Outcome.Timeout,(await client.Read(new(Query.Uptime),TestContext.Current.CancellationToken)).Status);
            Assert.Equal(Outcome.Failed,(await client.Read(new(Query.Serial),TestContext.Current.CancellationToken)).Status);
            Assert.Equal(Outcome.Denied,(await client.Read(new(Query.State),TestContext.Current.CancellationToken)).Status);
        }
        finally {root.Delete(true);}
    }
}
