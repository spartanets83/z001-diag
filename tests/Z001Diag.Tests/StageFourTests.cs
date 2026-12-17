using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class StageFourTests
{
    // Construct the real policy with non-loopback metadata. Replace only the transport
    // before opening any socket. No redirect API or test hook in production code.
    private static Connection TestTransport(Catalog data,TraceWriter trace,int port)
    {
        var card=new SelectedAdapter(IPAddress.Parse("169.254.10.10"),IPAddress.Parse("255.255.0.0"));
        var link=new Connection(data,"sea",card,null,trace,trace.Reject,new(12,11.8m,60),port);
        static FieldInfo Field(string name)=>typeof(Connection).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!;
        var guard=(ReadOnlyGuard)Field("guard").GetValue(link)!;
        Field("discovery").SetValue(link,new Discovery(SelectedAdapter.Find(IPAddress.Loopback),guard,0xe80,port));
        Field("candidates").SetValue(link,new List<IPAddress>{IPAddress.Loopback});
        return link;
    }

    [Fact]
    public void AdditionsCannotAuthorizeMotion()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var folder=dir.CreateSubdirectory("signals");
            var data=new Catalog();
            var row=data.Get("signals","vddm_speed");
            row["did"]="0011";
            File.WriteAllText(Path.Combine(folder.FullName,"unsafe.yaml"),"["+row.ToJsonString()+"]");
            List<string> errors=[];
            var changed=new Catalog(dir.FullName,errors.Add);
            Assert.Contains("SAFE-05",Assert.Single(errors));
            Assert.Equal("E36E",changed.Get("signals","vddm_speed")["did"]!.ToString());
            Assert.True(data.DriveSafe.SetEquals(changed.DriveSafe));
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public async Task E14PhysicalPolicy()
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(35));
        var token=stop.Token;
        var data=new Catalog();
        var signals=Parameter.List(data,false);
        Assert.Equal(5,signals.Count(p=>p.DriveSafe));
        var model=data.Get("models","zeekr001-2024");
        var speed=model["by_module"]!["VDDM"]!.AsObject();
        model["signals"]!.AsObject().Remove("4802");
        var endpoint=new IPEndPoint(IPAddress.Loopback,TestPorts.Get(39190));
        var server=new Server(endpoint,new Vehicle(data,"zeekr001-2024"),new(Announce:true,DelayMin:0,DelayMax:0));
        var timer=Stopwatch.StartNew();
        ConcurrentQueue<(double Time,string Uds)> seen=[];
        server.Received=(_,b)=>seen.Enqueue((timer.Elapsed.TotalSeconds,Convert.ToHexString(b)));
        var running=server.RunAsync(token);
        try
        {
            using var trace=new TraceWriter(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".jsonl"),endpoint.Address,endpoint.Address,0xe80,"sea");
            await using var link=TestTransport(data,trace,endpoint.Port);
            await link.Connect(token);
            Assert.True(link.CanDrive(0x1635,0x4801));
            Assert.False(link.CanDrive(0x1635,0x4802));
            speed["E36E"]="2000";
            await link.Refresh(token);
            Assert.True(link.Moving);
            Assert.False(link.ConfirmStopped());
            await Assert.ThrowsAsync<GuardViolation>(()=>link.Signal("pack_current",token));
            seen.Clear();
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(token);
            ConcurrentQueue<Observation> samples=[];
            var work=new LivePoll(link).Run(signals.Where(p=>p.Id is "hv_soc" or "pack_current" or "odometer"),samples.Enqueue,cancel.Token);
            async Task Until(Func<bool> test)
            {
                while(!test()) { if(work.IsCompleted) await work; await Task.Delay(20,token); }
            }
            await Until(()=>seen.Count(x=>x.Uds=="22E36E")>=2);
            Assert.All(samples,x=>Assert.Equal("hv_soc",x.Signal.Id));
            Assert.NotEmpty(samples);
            foreach(var item in seen)
            {
                var window=seen.Where(x=>x.Time>=item.Time && x.Time<item.Time+1).ToArray();
                Assert.True(window.Length<=10);
                Assert.True(window.Count(x=>x.Uds==item.Uds)<=2);
            }
            speed.Remove("E36E");
            await Until(()=>link.SpeedLost);
            Assert.False(link.ConfirmStopped());
            speed["E36E"]="0000";
            await Until(()=>!link.Moving);
            Assert.True(link.SpeedLost);
            Assert.True(link.ConfirmStopped());
            await Until(()=>samples.Any(x=>x.Signal.Id=="odometer"));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>work);
            Assert.True(link.Connected);
            model["signals"]!.AsObject().Remove("4801");
            server.Disconnect();
            await link.Refresh(token);
            Assert.Equal(2,server.Activations);
            Assert.False(link.CanDrive(0x1635,0x4801));
            Assert.True(link.CanDrive(0x1635,0x497c));
        }
        finally { stop.Cancel(); await running; }
    }
}
