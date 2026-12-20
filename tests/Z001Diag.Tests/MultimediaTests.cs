using Avalonia.Headless.XUnit;
using Z001Diag.Adb;
using Z001Diag.App;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

internal sealed class FakeDevice : IDisposable
{
    internal readonly DirectoryInfo Root=Directory.CreateTempSubdirectory("fake adb ");
    internal string PathTo(string name)=>Path.Combine(Root.FullName,name);
    internal string Exe=>PathTo(OperatingSystem.IsWindows()?"adb.exe":"adb");
    internal string[] Journal=>File.ReadAllLines(PathTo("argv.jsonl"));
    internal void Scenario(string mode)=>File.WriteAllText(PathTo("mode"),mode);
    public FakeDevice()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(!File.Exists(Path.Combine(dir.FullName,"Z001Diag.slnx")))dir=dir.Parent!;
        var source=Path.Combine(dir.FullName,"tests","FakeAdb","bin",new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name,"net10.0");
        foreach(var file in Directory.GetFiles(source,"adb*"))File.Copy(file,PathTo(Path.GetFileName(file)));
        Assert.True(File.Exists(Exe));
    }
    public void Dispose()=>Root.Delete(true);
}

public sealed partial class BatteryTests
{
    [Fact]
    public void WheelComparison()
    {
        var tyre=new Measurement("TIRE_PRESSURE",1,"kPa",240,DateTime.UtcNow,"VHAL",null);
        decimal? Delta(Measurement peer)=>tyre.Difference(peer,TimeSpan.FromSeconds(10));
        Assert.Equal(2,Delta(tyre with {Source="DoIP synthetic",Value=238}));
        Assert.Null(Delta(tyre with {Area=2}));
        Assert.Null(Delta(tyre with {Unit="bar"}));
        Assert.Null(Delta(tyre with {At=tyre.At.AddHours(1)}));
        Assert.Null(Delta(tyre with {Key="SOC_BMS"}));
    }

    [AvaloniaFact]
    public async Task E21SaveAndReopen()
    {
        using var fake=new FakeDevice();
        var vm=new Workspace(new(fake.Root.FullName,fake.PathTo("sessions"),true),39193);
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(true);
            Assert.True(vm.Online);
            var id=vm.Session!.Id;
            window.Navigate(8);
            vm.ConfigureAdb(true,fake.Exe);
            await vm.FindDevices();
            vm.ChooseDevice(1);
            File.WriteAllText(fake.PathTo("responses.json"),System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,string>{
                ["shell getprop ro.product.model"]="DHU 001\n"+PrivacyTests.Input,
                ["shell cmd car_service get-property-value 291504644 0"]="unknown-vhal "+PrivacyTests.Input,
                ["shell cmd car_service get-property-value 392168201 1"]="value=240"
            }));
            await vm.ReadMedia();
            Assert.NotNull(vm.Media);
            var soc=Assert.Single(vm.Media.Values,v=>v.Key=="SOC_DHU");
            Assert.Equal(60m,soc.Value);
            Assert.Contains("EV_BATTERY_LEVEL / INFO_EV_BATTERY_CAPACITY",soc.Source);
            Assert.Equal(240,vm.Media.Values.Single(v=>v.Key=="TIRE_PRESSURE" && v.Area==1).Value);
            Assert.Empty(new TraceFile(vm.TracePath!).Audit(vm.Data.Hazards,vm.Data.DriveSafe));
            foreach(string path in Directory.EnumerateFiles(vm.Library.Folder(id)))
                PrivacyTests.Clean(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));
            await Capture(window,vm,"dhu");
            fake.Scenario("error");
            await vm.FindDevices();
            Assert.Equal("adbFailed",vm.AdbStatus);
            Assert.True(vm.Online);
            await Capture(window,vm,"dhu-failure");
            await vm.DisconnectCommand.ExecuteAsync(null);
            vm.Media=null;
            vm.Open(id,false);
            Assert.NotNull(vm.Media);
            var original=System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                var at=vm.Media.Report.At;
                foreach(bool russian in new[]{true,false})
                {
                    vm.Settings.Russian=russian;
                    System.Globalization.CultureInfo.CurrentCulture=new(russian?"en-US":"ru-RU");
                    var expected=at.ToLocalTime().ToString("g",new System.Globalization.CultureInfo(russian?"ru-RU":"en-US"));
                    Assert.Equal(expected,window.MediaDate(at));
                }
            }
            finally {System.Globalization.CultureInfo.CurrentCulture=original;}
            Assert.Equal(soc,vm.Media.Values.Single(v=>v.Key=="SOC_DHU"));
            Assert.Contains(vm.Media.Values,v=>v.Diagnostics!=null && v.Diagnostics.Any(d=>d.Text.Contains("unknown-vhal")));
            PrivacyTests.Clean(System.Text.Json.JsonSerializer.Serialize(vm.Media));
        }
        finally {window.Close();}
    }

    [AvaloniaFact]
    public async Task E21FullBackup()
    {
        using var fake=new FakeDevice();
        var vm=new Workspace(new(fake.Root.FullName,fake.PathTo("sessions"),true));
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            window.Navigate(8);
            vm.ConfigureAdb(true,fake.Exe);
            await vm.FindDevices();
            vm.ChooseDevice(1);
            Assert.Equal(1,vm.SelectedDevice);
            vm.BackupStorage=true;
            await vm.BackupMedia();
            var done=Assert.IsType<BackupResult>(vm.Backup);
            Assert.Equal("backupSaved",vm.AdbStatus);
            Assert.False(done.Partial);
            Assert.StartsWith(Path.Combine(fake.Root.FullName,"backups"),done.Folder);
            string At(string name)=>Path.Combine(done.Folder,name.Replace('/',Path.DirectorySeparatorChar));
            foreach(string name in new[]{"info/getprop.txt","info/settings-secure.txt","info/dumpsys.txt","info/logcat.txt",
                "apk/com.android.car/CarService.apk","apk/com.zeekr.test/base.apk","apk/com.zeekr.test/split_config.ru.apk",
                "storage/sdcard.tar","manifest.json","README.txt"})
                Assert.True(File.Exists(At(name)),name);
            Assert.False(Directory.Exists(At("apk/com.bad.one")));
            Assert.Contains("[ro.product.model]",File.ReadAllText(At("info/getprop.txt")));
            foreach(var item in done.Items.Where(i=>i.Size>0))
                Assert.Equal(item.Sha256,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(At(item.Path)))));
            Assert.Empty(Directory.GetFiles(done.Folder,"*.part",SearchOption.AllDirectories));
            // Only allowed, read-only commands reached adb; nothing writes to the device.
            foreach(string line in fake.Journal)
            {
                var args=System.Text.Json.JsonSerializer.Deserialize<string[]>(line)!;
                Assert.True(AdbPolicy.Allowed(args,args.Length>1 && args[0]=="-s"?args[1]:null),line);
                Assert.DoesNotContain(args,a=>a is "install" or "push" or "rm" or "reboot" or "put" or "uninstall" or "restore" or "root" or "remount");
            }
            await Capture(window,vm,"dhu-backup");
            vm.BackupStorage=false;
            await vm.BackupMedia();
            Assert.False(vm.Backup!.Storage);
            Assert.DoesNotContain(vm.Backup.Items,i=>i.Path.StartsWith("storage/",StringComparison.Ordinal));
            fake.Scenario("lost");
            await vm.BackupMedia();
            Assert.Equal("backupPartial",vm.AdbStatus);
        }
        finally {window.Close();}
    }

    [AvaloniaFact]
    public async Task E21Select()
    {
        using var fake=new FakeDevice();
        var vm=new Workspace(new(fake.Root.FullName,fake.PathTo("sessions"),true));
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            window.Navigate(8);
            await vm.FindDevices();
            Assert.False(File.Exists(fake.PathTo("argv.jsonl")));
            vm.ConfigureAdb(true,fake.Exe);
            await vm.FindDevices();
            Assert.Equal(3,vm.Devices.Length);
            vm.ChooseDevice(2);
            Assert.Equal("adbUnauthorized",vm.AdbStatus);
            vm.ChooseDevice(1);
            Assert.Equal(1,vm.SelectedDevice);
            Assert.Equal("adbSelected",vm.AdbStatus);
            var token=TestContext.Current.CancellationToken;
            Assert.Equal("device",(await vm.Dh!.Read(new(Query.State),token)).Text.Trim());
            Assert.Equal("[\"-s\",\"TEST2\",\"get-state\"]",fake.Journal.Last());
            fake.Scenario("lost");
            Assert.Equal(Outcome.Failed,(await vm.Dh.Read(new(Query.State),token)).Status);
            Assert.Equal(Outcome.Denied,(await vm.Dh.Read(new(Query.State),token)).Status);
            foreach(var (mode,status) in new[]{("empty","adbEmpty"),("error","adbFailed"),("overflow","adbCut"),("offline","adbChoose")})
            {
                fake.Scenario(mode);
                await vm.FindDevices();
                Assert.Equal(status,vm.AdbStatus);
            }
            vm.ChooseDevice(0);
            Assert.Equal("adbOffline",vm.AdbStatus);
            fake.Scenario("hang");
            var work=vm.FindDevices();
            vm.AdbWork?.Cancel();
            await work;
            Assert.Equal("adbCancelled",vm.AdbStatus);
            vm.ConfigureAdb(true,fake.PathTo("absent"));
            await vm.FindDevices();
            Assert.Equal("adbMissing",vm.AdbStatus);
        }
        finally {window.Close();}
    }
}
