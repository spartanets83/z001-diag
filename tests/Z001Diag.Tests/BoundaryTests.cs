using System.Text.Json;
using Z001Diag.Adb;

namespace Z001Diag.Tests;

[CollectionDefinition("AdbEnvironment",DisableParallelization=true)]
public class AdbEnvironment { }

[Collection("AdbEnvironment")]
public class BoundaryTests
{
    [Fact]
    public async Task E21ActualArguments()
    {
        using var fake=new FakeDevice();
        var token=TestContext.Current.CancellationToken;
        var vars=new[]{"ANDROID_SERIAL","ADB_SERVER_SOCKET","ANDROID_ADB_SERVER_ADDRESS","ANDROID_ADB_SERVER_PORT",
            "ADB_SERVER_PORT","ADB_TRACE","ADB_VENDOR_KEYS","ADB_MDNS_AUTO_CONNECT","ADB_LIBUSB","PATH"};
        var saved=vars.ToDictionary(k=>k,Environment.GetEnvironmentVariable);
        try
        {
            foreach(string key in vars)Environment.SetEnvironmentVariable(key,"invalid-test-only");
            Environment.SetEnvironmentVariable("PATH",Path.PathSeparator+"."+Path.PathSeparator+fake.PathTo("empty"));
            Assert.Null(AdbClient.Resolve(null));
            Environment.SetEnvironmentVariable("PATH",fake.Root.FullName);
            Assert.Equal(fake.Exe,AdbClient.Resolve(null));
            var client=new AdbClient();
            Assert.Equal(Outcome.Ok,(await client.DiscoverAsync(token)).Status);
            Assert.True(client.Select("TEST2"));
            (Request Request,string Tail)[] reads=[
                (new(Query.State),"get-state"),(new(Query.Serial),"get-serialno"),
                (new(Query.Property,"ro.product.model"),"shell getprop ro.product.model"),
                (new(Query.File,"/proc/meminfo"),"shell cat /proc/meminfo"),
                (new(Query.ExecFile,"/proc/version"),"exec-out cat /proc/version"),
                (new(Query.Uptime),"shell uptime"),(new(Query.Disk),"shell df -h"),
                (new(Query.Packages,Detailed:true,Versions:true),"shell pm list packages -f --show-versioncode"),
                (new(Query.Package,"com.android.car"),"shell dumpsys package com.android.car"),
                (new(Query.Dropbox),"shell dumpsys dropbox --print"),
                (new(Query.Log,"events",Count:2000,Detailed:true),"shell logcat -d -b events -t 2000 -v threadtime"),
                (new(Query.CarDump),"shell dumpsys car_service"),
                (new(Query.CarConfig,"291504905"),"shell cmd car_service get-carpropertyconfig 291504905"),
                (new(Query.CarValue,"392168201",8),"shell cmd car_service get-property-value 392168201 8")];
            foreach(var (query,tail) in reads)
            {
                var read=await client.ReadAsync(query,token);
                Assert.Equal(Outcome.Ok,read.Status);
                Assert.Equal(("-s TEST2 "+tail).Split(' '),JsonSerializer.Deserialize<string[]>(fake.Journal.Last()));
                Assert.DoesNotContain("TEST2",read.Text);
            }
            var journal=fake.Journal;
            Assert.Equal(1+reads.Length,journal.Length);
            Assert.Equal("[\"devices\",\"-l\"]",journal[0]);
            foreach(string denied in new[]{"install","uninstall","push","root","unroot","remount","reboot","disable-verity",
                "shell","shell setprop","shell settings put","shell am","shell pm clear","shell input","shell svc",
                "shell logcat -c","bugreport","kill-server","start-server","shell cmd car_service set-property-value 291504905 0 0",
                "shell cmd car_service inject-vhal-event","shell cat /proc/../etc/passwd","shell dumpsys car_service --help",
                "shell pm list packages -a","exec-out sh","shell cmd car_service get-property-value 291504905 2147483648",
                "shell getprop ro.product.model;id","shell getprop ro.product.model\n","shell cat /proc/version\0","shell cat /proc/versiоn"})
            {
                Assert.False(AdbPolicy.Allowed(["-s","TEST2",..denied.Split(' ')],"TEST2"));
                Assert.Equal(Outcome.Denied,(await client.ReadAsync(new(Query.Property,denied),token)).Status);
                Assert.Equal(journal,fake.Journal);
            }
            foreach(var serial in new[]{"TEST3","TEST2 -s TEST1","--help","TEST2\n","TEST2\0","../TEST2","ТЕSТ2","TEST2|id"})
            {
                Assert.False(client.Select(serial));
                Assert.Equal(Outcome.Denied,(await client.ReadAsync(new(Query.State),token)).Status);
                Assert.Equal(journal,fake.Journal);
            }
            if(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string dir)
                File.Copy(fake.PathTo("argv.jsonl"),Path.Combine(dir,"..","E-21-argv.jsonl"));
        }
        finally {foreach(var pair in saved)Environment.SetEnvironmentVariable(pair.Key,pair.Value);}
    }
}
