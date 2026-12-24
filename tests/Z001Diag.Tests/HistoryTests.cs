using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    [Fact]
    public void E24Filters()
    {
        var date=new DateTime(2026,12,7,11,15,0,DateTimeKind.Local);
        var a=new Summary(Guid.NewGuid(),"XXX001AW0RS000001","sea",false,date,"complete");
        var b=a with {Started=date.AddHours(5)};
        var c=a with {Started=date.AddDays(1)};
        Assert.Equal(new[]{b,a},Shell.FilterSessions([a,c,b],"aw0",date,date));
        Assert.Empty(Shell.FilterSessions([a,c],"777",null,null));
        Assert.False(FaultCheck.SameVehicle("00000000000000000","00000000000000000"));
        Assert.False(FaultCheck.SameVehicle("XXX001AW0RS******","XXX001AW0RS******"));
    }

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
            List<Guid> ids=[];
            for(int i=0;i<5;i++)
            {
                var car=new Vehicle(data,"zeekr001-2024",192){Charge=new(data,"rest",192)};
                using var db=vm.Library.Create("zeekr001-2024",true);
                var shot=await new BatteryReader(data,car).Capture(TestContext.Current.CancellationToken,true);
                shot=shot with {At=DateTime.UtcNow.AddDays(i-5)};
                ids.Add(db.Id);
                if(i==1){shot.Fields.Remove("supply_v_dd02");shot.Fields.Remove("low_volt_rail");}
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
            Assert.NotNull(vm.Trend[0].SpreadMv);
            Assert.NotNull(vm.Trend[0].SupplyV);
            Assert.Null(vm.Trend[1].SupplyV);
            vm.Open(ids[0],true);
            Assert.Equal(95,vm.BatteryDifference!.Value.Before.Health);
            Assert.Equal(93,vm.BatteryDifference!.Value.After.Health);
            window.Navigate(10);
            await Capture(window,vm,"library");
            vm.Open(ids[3],true);
            Assert.Null(vm.BatteryDifference);
            vm.Open(ids[4],true);
            Assert.Null(vm.BatteryDifference);
            Assert.Equal("different",vm.Warning);
            Assert.False(vm.Online);
            var section=new BatterySection(vm.Record!,vm.Trend);
            Assert.Equal(192,section.Record.Snapshot.Cells!.Length);
            Assert.Equal(3,section.History.Count);
            window.historyVisible=true;
            window.Navigate(5);
            await Capture(window,vm,"history");
            vm.RemoveSession(ids[0]);
            Assert.Equal(2,vm.Trend.Count);
            vm.RemoveSession(last);
            Assert.Null(vm.Opened);
            Assert.Empty(vm.Trend);
        }
        finally {await CloseWindow(window);root.Delete(true);}
    }
}
