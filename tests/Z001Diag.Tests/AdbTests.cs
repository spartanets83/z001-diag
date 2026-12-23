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
            new(Query.AllPackages),new(Query.Apk,"/system/priv-app/CarService/CarService.apk"),new(Query.Storage),new(Query.File,"/proc/cpuinfo"),
            new(Query.Mounts),new(Query.Folders,"/"),new(Query.Tree,"/system/"),
            ..new[]{Access.Shell,Access.Adbd,Access.Su,Access.SuCommand}.SelectMany(a=>new Request[]{new(Query.Identity,As:a),new(Query.Partitions,As:a),
                new(Query.BlockNames,AdbPolicy.BlockNames,As:a),new(Query.BlockNames,AdbPolicy.BootNames,As:a),new(Query.Folders,"/data/",As:a),
                new(Query.Folders,"/data/user/",As:a),new(Query.Block,"/dev/block/by-name/boot_a",As:a),new(Query.Block,"/dev/block/vda12",As:a),
                new(Query.Tree,"/data/data/",As:a),new(Query.Tree,"/data/user/10/",As:a),new(Query.Tree,"/mnt/vendor/",As:a)})];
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
            new[]{"shell","pm","list","packages","-u"},new[]{"pull","/sdcard/","x"},
            // Root is used only to read: fixed shapes, one command, no shell, no writing form of cat, tar, ls or dd.
            new[]{"root"},new[]{"unroot"},new[]{"remount"},new[]{"shell","su"},new[]{"shell","su","0"},new[]{"shell","su","-c"},
            new[]{"shell","su","0","sh"},new[]{"shell","su","1000","id"},new[]{"shell","su","0","su","0","id"},new[]{"shell","su","0","setenforce","0"},
            new[]{"shell","su","0","rm","-rf","/data/data/"},new[]{"shell","su","0","mount","-o","remount,rw","/"},new[]{"shell","su","0","pm","list","features"},
            new[]{"shell","su","0","ls","-1p","/data/data/"},new[]{"shell","su","0","cat","/data/system/users/0.xml"},
            new[]{"exec-out","su","0","tar","-xf","-","/data/data/",AdbPolicy.Quiet},new[]{"exec-out","su","0","tar","-cf","/sdcard/x","/data/data/",AdbPolicy.Quiet},
            new[]{"exec-out","su","0","cat","/dev/block/by-name/boot_a",">/dev/block/by-name/boot_b"},new[]{"exec-out","su","0","cat","/dev/block/by-name/boot_a"},
            new[]{"exec-out","su","0","dd","if=/dev/zero","of=/dev/block/by-name/boot_a"},new[]{"exec-out","tar","-cf","-","/data/",AdbPolicy.Quiet},
            new[]{"exec-out","tar","-cf","-","/system/"},new[]{"shell","cat","/dev/block/by-name/boot_a",AdbPolicy.Quiet},new[]{"exec-in","id"}})
            Assert.False(AdbPolicy.Allowed(["-s","TEST",..tail],"TEST"),string.Join(" ",tail));
        foreach(string bad in new[]{"/","//","/proc/","/sys/","/dev/","/dev/block/","/d/","/apex/","/config/","/data_mirror/","/data/../proc/","/system","system/",
            "/data/x;reboot/","/data/$(id)/","/data/a b/","/data/`id`/","/data/a/b/c/d/","/data/-rf/","/data/.x/","/data//data/"})
            Assert.False(AdbPolicy.Allowed(new Request(Query.Tree,bad,As:Access.Su).Build("TEST"),"TEST"),bad);
        foreach(string bad in new[]{"/dev/block/","/dev/block/by-name/","/dev/block/by-name","/dev/block/by-name/../sda","/dev/mem","/dev/block/by-name/a;reboot",
            "/dev/block/by-name/a b","/dev/block/x/y","/data/data/com.x/databases/x.db","/dev/block/by-name/-x"})
            Assert.False(AdbPolicy.Allowed(new Request(Query.Block,bad,As:Access.Su).Build("TEST"),"TEST"),bad);
        Assert.False(AdbPolicy.Allowed(new Request(Query.Folders,"/data/data/",As:Access.Su).Build("TEST"),"TEST"));
        Assert.Throws<ArgumentException>(()=>new Request(Query.Uptime,As:Access.Su).Build("TEST"));
        Assert.Throws<ArgumentException>(()=>new Request(Query.Block,As:Access.Su).Build("TEST"));
        Assert.False(AdbPolicy.Allowed(new Request(Query.Log,Count:2001).Build("TEST"),"TEST"));
        Assert.False(AdbPolicy.Allowed(new Request(Query.CarValue,"291504905",1).Build("TEST"),"TEST"));
    }

    [Fact]
    public void PartitionChoice()
    {
        const string sizes="major minor  #blocks  name\n\n 253 0 1000 vda\n 253 1 64 vda1\n 253 11 32 vda11\n 253 12 500 vda12\n 7 0 10 loop0\n 252 0 300 dm-0\n"+
            " 179 0 90 mmcblk0\n 179 1 80 mmcblk0p1\n 179 8 4 mmcblk0rpmb\n 1 0 8 ram0\n 254 0 99 zram0\n";
        // No names: kernel devices without mirrors, whole disks and RPMB; userdata is known by its mount.
        var (images,skipped)=AdbClient.Images("","",sizes,"/dev/block/vda12 /data ext4 rw 0 0\n");
        Assert.Equal([new("vda1","/dev/block/vda1",65536),new("vda11","/dev/block/vda11",32768),new("mmcblk0p1","/dev/block/mmcblk0p1",81920)],images);
        Assert.Equal([new("images/vda","wholeDisk"),new("images/vda12","filesInstead"),new("images/mmcblk0","wholeDisk"),new("images/mmcblk0rpmb","notReadable")],skipped);
        // Names win; the bootdevice folder is the second choice; an unknown size stays unknown; an odd name is not sent to the device.
        const string link="lrwxrwxrwx 1 root root 16 1970-01-05 12:00 ";
        (images,skipped)=AdbClient.Images("ls: /dev/block/by-name/: No such file or directory",
            link+"modem -> /dev/block/vda11\r\n"+link+"odd$(id) -> /dev/block/vda1\r\n"+link+"extra -> /dev/block/vdb7\r\n",sizes,"");
        Assert.Equal([new("modem","/dev/block/bootdevice/by-name/modem",32768),new("extra","/dev/block/bootdevice/by-name/extra",null)],images);
        Assert.Equal([new BackupSkip("images/odd$(id)","name")],skipped);
        Assert.Empty(AdbClient.Images("","","","").Images);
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
