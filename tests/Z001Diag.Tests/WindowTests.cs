using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Storage;

[assembly: AvaloniaTestApplication(typeof(Z001Diag.Tests.Headless))]
namespace Z001Diag.Tests;

public class Headless
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Desktop>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing=false });
}
public class WindowTests
{
    private sealed class Cards : ICards
    {
        public IEnumerable<Card> Enumerate() => [new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }

    [AvaloniaFact]
    public async Task AdapterSafetyAndRefusal()
    {
        var root=Directory.CreateTempSubdirectory();
        var paths=new Locations(root.FullName,Path.Combine(root.FullName,"sessions"),true);
        var folder=Directory.CreateDirectory(Path.Combine(paths.Config,"data","battery"));
        File.WriteAllText(Path.Combine(folder.FullName,"thresholds.yaml"),
            """[{"id":"safe6","status":"experimental","source":"project","definition":{"warn_below_v":9,"stop_long_ops_below_v":8,"idle_seconds":601}}]""");
        var vm=new Workspace(paths);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var server=new Server(new(IPAddress.Loopback,13400),new(vm.Data,"zeekr001-2024"),new(Announce:true,LowVoltage:true));
        var running=server.RunAsync(lifetime.Token);
        var window=new Shell(vm,new Cards(),automatic:false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),b=>b.Text==vm.Text("unsafe"));
            Assert.Equal(new Safety(12,11.8m,60),vm.Safety);
            vm.Settings.Tester="0x1FFF";
            vm.Save();
            Assert.Equal("badTester",vm.Warning);
            Assert.Null(vm.Settings.Tester);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online);
            Assert.False(vm.Demo);
            Assert.Equal("Stopped",vm.Warning);
            await vm.ScanCommand.ExecuteAsync(true);
            Assert.Empty(vm.Modules);
            await vm.DisconnectCommand.ExecuteAsync(null);
            server.Configure(new(Announce:true,Activation:1));
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.Equal("Busy",vm.Warning);
            Assert.Equal<byte?>(1,vm.Refusal);
            var prior=vm.TracePath;
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.Equal(prior,vm.TracePath);
            foreach (var entry in vm.Library.List(_=>Assert.Fail()))
            {
                string log=vm.Library.Trace(entry.Id);
                Assert.Empty(new TraceFile(log).Audit(vm.Data.Hazards));
                if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                    File.Copy(log,Path.Combine(traces,entry.Id+".jsonl"));
            }
        }
        finally {window.Close(); lifetime.Cancel();await running;root.Delete(true);}
    }

    [AvaloniaFact]
    public async Task E10()
    {
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true));
        var window=new Shell(vm,automatic:false);
        try
        {
            window.Show();
            string folder = Directory.CreateDirectory(Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") ?? root.FullName).FullName;
            void Shot(string name)
            {
                window.UpdateLayout();
                using var frame=window.CaptureRenderedFrame();
                Assert.Equal((int)window.Width,frame!.PixelSize.Width);
                Assert.Equal((int)window.Height,frame.PixelSize.Height);
                string file=Path.Combine(folder,name+".png");
                frame.Save(file,Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                Assert.True(new FileInfo(file).Length>5000);
            }
            Shot("first-run");
            Assert.False(vm.Settings.Accepted);
            vm.AcceptCommand.Execute(null);
            Assert.True(vm.Settings.Accepted);
            vm.Settings.Theme=2;
            vm.Settings.Russian=true;
            vm.Save();
            await vm.ConnectCommand.ExecuteAsync(true);
            Assert.True(vm.Online,vm.Warning);
            Assert.True(vm.Demo);
            Assert.Contains("*",vm.DisplayVin);
            Assert.True(vm.Session!.Header().Demo);
            Assert.True((bool)new TraceFile(vm.TracePath!).Header["demo"]!);
            await vm.Tick();
            await vm.ScanCommand.ExecuteAsync(false);
            Assert.Equal("16980",vm.Passport!.Odometer);
            Assert.Equal("2024.02",vm.Passport.Software);
            Assert.Equal(56,vm.Passport!.Blocks);
            Assert.Equal(192,vm.Passport.Groups);
            Assert.Contains(vm.Modules,m=>m.Status=="unknown");
            Assert.Contains(vm.Modules,m=>m.Name=="HUD" && m.Physical && !m.Functional);
            var id=vm.Session.Id;
            foreach (bool russian in new[] {true,false})
            foreach (int theme in new[] {1,2})
            foreach (int width in new[] {1280,1920})
            {
                window.Width=width;window.Height=width==1280?720:1080;
                vm.Settings.Russian=russian;
                vm.Settings.Theme=theme;
                vm.Save();
                for(int i=0;i<13;i++)
                {
                    window.Navigate(i);
                    Shot($"{(russian?"ru":"en")}-{(theme==1?"light":"dark")}-{width}-{i+1:00}");
                }
            }
            window.Width=1280;window.Height=720;
            window.Navigate(2);
            var scan=vm.ScanCommand.ExecuteAsync(true);
            await Task.Delay(1500,TestContext.Current.CancellationToken);
            Shot("progress");
            vm.ScanCommand.Cancel();
            await scan;
            Assert.Equal("cancelled",vm.Warning);
            using var frame=window.CaptureRenderedFrame();
            Assert.Equal(1280,frame!.PixelSize.Width);
            await vm.DisconnectCommand.ExecuteAsync(null);
            Assert.False(vm.Online);
            if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(vm.TracePath!,Path.Combine(traces,"window.jsonl"));
            vm.Open(id,false);
            Assert.NotEmpty(vm.Modules);
            window.Navigate(0);
            Shot("adapters");
        }
        finally {window.Close(); root.Delete(true);}
    }
}
