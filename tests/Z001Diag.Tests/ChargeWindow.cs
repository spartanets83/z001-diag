using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    [AvaloniaFact]
    public async Task E20ChargeThroughWindow()
    {
        var token=TestContext.Current.CancellationToken;
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true),TestPorts.Get(39185)){Simulation="dc"};
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(true);
            Assert.True(vm.Online);
            var id=vm.Session!.Id;
            window.Navigate(6);
            var recording=vm.RecordChargeCommand.ExecuteAsync(null);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            while(vm.Points.Count<2 && !recording.IsCompleted) await Task.Delay(50,deadline.Token);
            vm.RecordChargeCommand.Cancel();
            await recording;
            Assert.True(vm.Points.Count>=2,vm.Warning);
            Assert.NotNull(vm.Difference);
            Assert.Equal("chargeDelta",vm.Charge!.Reason);
            Assert.True(vm.Points[^1].Counter>vm.Points[0].Counter);
            Assert.True(vm.Points[0].Volts>600);
            var chargeId=vm.ChargeId;
            var observations=vm.Points.ToArray();
            string file=vm.TracePath!;
            await vm.DisconnectCommand.ExecuteAsync(null);
            vm.Open(id,false);
            Assert.False(vm.Online);
            Assert.Equal(chargeId,vm.ChargeId);
            Assert.Equal(observations,vm.Points);
            Assert.Equal("chargeDelta",vm.Charge!.Reason);
            Assert.Empty(new TraceFile(file).Audit(vm.Data.Hazards,vm.Data.DriveSafe));
            if(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(file,Path.Combine(traces,"charge-window.jsonl"));
        }
        finally {window.Close();root.Delete(true);}
    }
}
