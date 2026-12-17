using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    [AvaloniaFact]
    public async Task E19History()
    {
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true));
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            var data=vm.Data;
            var series=await ChargeSeries(data,"dc");
            var first=ChargeAnalysis.Calculate(data,series,Plate);
            Guid last=default;
            for(int i=0;i<5;i++)
            {
                var car=new Vehicle(data,"zeekr001-2024",192){Charge=new(data,"rest",192)};
                using var db=vm.Library.Create("zeekr001-2024",true);
                var shot=await new BatteryReader(data,car).Capture(TestContext.Current.CancellationToken,true);
                shot=shot with {At=DateTime.UtcNow.AddDays(i-5)};
                shot.Fields["soh_bms"]=shot.Fields["soh_bms"] with {Number=95-i};
                var result=first with {CounterHealth=95-i,CounterAh=Plate.Value*(95-i)/100};
                Guid recording=Guid.NewGuid();
                foreach(var point in series.Take(2))db.AppendCharge(recording,point);
                var saved=new EnergyRecord(shot,Assessment.Evaluate(data,shot,"NCM"),i==3?"LFP":"NCM",
                    (i*1000).ToString(),Plate,recording,result,[],false);
                db.Identify(i==4?"XXX001AW0RS000099":car.Vin,"zeekr001-2024");
                db.SaveEnergy(saved);
                db.Finish("complete");
                if(i==2) last=db.Id;
            }
            vm.Open(last,false);
            Assert.Equal(3,vm.Trend.Count);
            Assert.Equal([95m,94m,93m],vm.Trend.Select(x=>x.Health!.Value));
            Assert.Equal(["0","1000","2000"],vm.Trend.Select(x=>x.Odometer));
            Assert.True(vm.Trend[0].CapacityAh>vm.Trend[^1].CapacityAh);
            Assert.Equal(2,vm.Points.Count);
            Assert.False(vm.Online);
            var section=new BatterySection(vm.Record!,vm.Trend);
            Assert.Equal(192,section.Record.Snapshot.Cells!.Length);
            Assert.Equal(3,section.History.Count);
            window.historyVisible=true;
            window.Navigate(5);
            await Capture(window,vm,"history");
        }
        finally {window.Close();root.Delete(true);}
    }
}
