using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    private sealed class Cards:ICards { public IEnumerable<Card> Enumerate()=>[]; }
    private static async Task Capture(Shell window,Workspace vm,string page)
    {
        if(Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is not string dir) return;
        foreach(bool ru in new[]{true,false})
        foreach(int theme in new[]{1,2})
        foreach(int width in new[]{1280,1920})
        {
            vm.Settings.Russian=ru;
            Assert.Equal(ru?"км/ч В А кВт мВ Ом/В °C А·ч кВт·ч":"km/h V A kW mV Ω/V °C Ah kWh",
                string.Join(" ",new[]{"km/h","V","A","kW","mV","Ω/V","C","Ah","kWh"}.Select(window.Unit)));
            vm.Settings.Theme=theme;
            window.Width=width;
            window.Height=width==1280?720:1080;
            vm.Save();
            window.UpdateLayout();
            await Task.Delay(170,TestContext.Current.CancellationToken);
            using var frame=window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(dir,$"{page}-{(ru?"ru":"en")}-{theme}-{width}.png"),
                Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    // Shell cancels the first Close, releases the session and the log, then closes itself.
    // Windows refuses to delete the folder until that has finished.
    private static async Task CloseWindow(Shell window)
    {
        var closed=new TaskCompletionSource();
        window.Closed+=(_,_)=>closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [AvaloniaFact]
    public async Task E17Window()
    {
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true),39188);
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(true);
            Assert.True(vm.Online);
            window.Navigate(5);
            await vm.BatteryCommand.ExecuteAsync(null);
            Assert.NotNull(vm.Battery);
            Assert.Equal(192,vm.Battery.Cells!.Length);
            Assert.Equal([37],vm.Assessment!.Outliers);
            Assert.Equal(vm.Battery.Number("pack_voltage"),(await vm.Link!.Signal("pack_voltage",TestContext.Current.CancellationToken)).Value);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<Border>(),b=>ToolTip.GetTip(b)?.ToString()?.StartsWith("#37 ",StringComparison.Ordinal)==true);
            await Capture(window,vm,"battery");
            window.Navigate(7);
            await Capture(window,vm,"supply");
            vm.Points=await ChargeSeries(vm.Data,"dc");
            vm.ChargeId=Guid.NewGuid();
            foreach (var point in vm.Points) vm.Session!.AppendCharge(vm.ChargeId,point);
            vm.Points=vm.Session!.ChargePoints<ChargePoint>(vm.ChargeId);
            vm.Calculate();
            Assert.Equal(91,vm.Charge!.CounterHealth);
            await Capture(window,vm,"charge");
            var at=vm.Points[10].At;
            var shot=new BatterySnapshot(at,new(){
                ["pack_current"]=new("pack_current","1635","4802","7F2222",at,"test","NRC 22","A")
            });
            vm.Points[10]=ChargePoint.From(shot);
            vm.ChargeId=Guid.NewGuid();
            foreach(var point in vm.Points)vm.Session.AppendCharge(vm.ChargeId,point with {Volts=null});
            vm.Points=vm.Session.ChargePoints<ChargePoint>(vm.ChargeId);
            Assert.Contains("pack_current=NRC 22",vm.Points[10].Missing);
            vm.Calculate();
            Assert.Equal(91,vm.Charge!.CounterHealth);
            Assert.InRange(vm.Charge.IntegratedHealth!.Value,89,93);
            Assert.Null(vm.Charge.EnergyKwh);
            Assert.Null(vm.Charge.Resistance);
            vm.Points=await ChargeSeries(vm.Data,"estimated");
            vm.Plate=new(100,"kWh","full","user");
            vm.Chemistry="NCM";
            vm.Calculate();
            window.Navigate(7);
            window.UpdateLayout();
            string Labels()=>string.Join(" ",window.GetVisualDescendants().OfType<TextBlock>().Select(b=>b.Text));
            Assert.Contains(vm.Text("ratedEstimate"),Labels());
            Assert.Contains(vm.Text("preliminary"),Labels());
            Assert.InRange(91m,vm.Charge!.Lower!.Value,vm.Charge.Upper!.Value);
            await Capture(window,vm,"estimated");
            vm.Plate=new(75,"kWh","full","user");
            vm.Calculate();
            window.Navigate(7);
            window.UpdateLayout();
            Assert.Contains(vm.Text("ratingConflict"),Labels());
            Assert.Null(vm.Charge!.Health);
            Assert.Empty(new TraceFile(vm.TracePath!).Audit(vm.Data.Hazards,vm.Data.DriveSafe));
            if(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(vm.TracePath!,Path.Combine(traces,"battery.jsonl"));
        }
        finally {await CloseWindow(window);root.Delete(true);}
    }
}
