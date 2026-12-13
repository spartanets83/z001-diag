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
    [AvaloniaFact]
    public async Task E10()
    {
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true));
        var window=new Shell(vm,automatic:false);
        try
        {
            window.Show();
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
            for(int i=0;i<13;i++) window.Navigate(i);
            using var frame=window.CaptureRenderedFrame();
            Assert.Equal(1280,frame!.PixelSize.Width);
            await vm.DisconnectCommand.ExecuteAsync(null);
            Assert.False(vm.Online);
        }
        finally {window.Close(); root.Delete(true);}
    }
}
