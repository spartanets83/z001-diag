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
            window.Navigate(7);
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
