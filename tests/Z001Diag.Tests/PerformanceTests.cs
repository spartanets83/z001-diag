using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class PerformanceTests
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()=>[new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }
    private record Request(double Start,string Address,string Uds);
    private record Interval(string Phase,string Address,string Uds,double Seconds);
    [AvaloniaFact]
    public async Task E25Latency()
    {
        if(Environment.GetEnvironmentVariable("Z001_PHASES") is not string folder)return;
        Directory.CreateDirectory(folder);
        var root=Directory.CreateTempSubdirectory();
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true),39198);
        var data=vm.Data;
        data.Get("models","zeekr001-2024")["fictional"]!.AsObject().Remove("RCMR");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var byModule=data.Get("models","zeekr001-2024")["by_module"]!;
        byModule["VGM"]!["F19A"]="1234";
        byModule["BECM"]!["F12C"]="F180F186";
        byModule["VDDM"]!["F1AB"]="AABB";
        byModule["BECM"]!["F80A"]="010203";
        var car=new Vehicle(data,"zeekr001-2024");
        car.Reads["CEM"]=MultiRead.Strict;
        car.Reads["HUD"]=MultiRead.FirstOnly;
        var server=new Server(new(IPAddress.Loopback,39198),car,
            new(Announce:true,DelayMin:50,DelayMax:50,Stress:true));
        var timer=new Stopwatch();
        ConcurrentQueue<Request> journal=[];
        server.Received=(target,bytes)=>journal.Enqueue(new(timer.Elapsed.TotalSeconds,$"0x{target:X4}",Convert.ToHexString(bytes)));
        var running=server.RunAsync(stop.Token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online,vm.Warning);
            window.Navigate(1);
            foreach(string name in new[]{"cold","repeat"})
            {
                journal.Clear();
                timer.Restart();
                await vm.ScanCommand.ExecuteAsync(true);
                window.UpdateLayout();
                timer.Stop();
                Assert.NotNull(vm.Passport);
                Assert.Equal(55,vm.Passport.Blocks);
                Assert.NotNull(vm.Battery);
                Assert.NotNull(vm.Check);
                Assert.Equal("complete",vm.Check.State);
                foreach(string did in new[]{"F19A","F12C","F1AB","F80A"})
                    Assert.Contains(vm.Fields,f=>f.Did==did && f.Raw.Length>0);
                var all=journal.ToArray();
                int firstFault=Array.FindIndex(all,r=>r.Uds.StartsWith("19",StringComparison.Ordinal));
                int lastFault=Array.FindLastIndex(all,r=>r.Uds.StartsWith("19",StringComparison.Ordinal));
                var rows=all.Select((r,i)=>new Interval(
                    r.Uds=="3E00"?"discovery":i>lastFault?"battery":
                    r.Uds.StartsWith("19",StringComparison.Ordinal)?"faults":
                    i>=firstFault || r.Uds is "22E36E" or "22DD0A" or "22DD02"?"monitor":"identity",
                    r.Address,r.Uds,(i+1<all.Length?all[i+1].Start:timer.Elapsed.TotalSeconds)-r.Start)).ToList();
                rows.Insert(0,new("startup","","",all[0].Start));
                var summary=new {Blocks=vm.Passport.Blocks,DelayMs=50,Seconds=timer.Elapsed.TotalSeconds,
                    Fields=vm.Fields.Count,Codes=vm.Check.Codes.Count,Requests=all.Length,
                    Groups=all.Count(r=>r.Uds.StartsWith("22",StringComparison.Ordinal) && r.Uds.Length>6),
                    Phases=rows.GroupBy(r=>r.Phase).Select(g=>new {Phase=g.Key,Seconds=g.Sum(r=>r.Seconds),Requests=g.Count(r=>r.Uds!="")}),
                    ByAddress=rows.Where(r=>r.Address!="").GroupBy(r=>r.Address).OrderBy(g=>g.Key).Select(g=>new {
                        Address=g.Key,Seconds=g.Sum(r=>r.Seconds),Requests=g.Count(),
                        Phases=g.GroupBy(r=>r.Phase).ToDictionary(p=>p.Key,p=>new {Count=p.Count(),Seconds=p.Sum(r=>r.Seconds)})})};
                File.WriteAllText(Path.Combine(folder,name+".json"),JsonSerializer.Serialize(summary,new JsonSerializerOptions{WriteIndented=true}));
                File.WriteAllText(Path.Combine(folder,name+"-requests.json"),JsonSerializer.Serialize(rows));
                if(name=="repeat")
                {
                    Assert.DoesNotContain(all,r=>r.Uds=="22F190");
                    Assert.Contains(all,r=>r.Uds=="22DD01");
                    Assert.Contains(all,r=>r.Uds=="22F186");
                }
                if(Environment.GetEnvironmentVariable("Z001_BASELINE")=="1")break;
            }
            await vm.DisconnectCommand.ExecuteAsync(null);
            File.Copy(vm.TracePath!,Path.Combine(folder,"trace.jsonl"),true);
            Assert.Empty(new TraceFile(vm.TracePath!).Audit(data.Hazards,data.DriveSafe));
        }
        finally {window.Close();stop.Cancel();await running;root.Delete(true);}
    }
}
