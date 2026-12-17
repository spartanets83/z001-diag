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
            SetPeerMetadata(link,endpoint.Port);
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

    // Only metadata used by Address and trace logging. The connected TCP socket
    // is still bound to loopback and has no destination argument on writes.
    private static void SetPeerMetadata(Connection link,int port)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var channel=typeof(Connection).GetField("channel",flags)!.GetValue(link);
        typeof(DiagnosticChannel).GetField("peer",flags)!.SetValue(channel,
            new IPEndPoint(IPAddress.Parse("192.0.2.1"),port));
        Assert.False(IPAddress.IsLoopback(link.Address!));
    }

    [Theory]
    [InlineData(0x11)]
    [InlineData(0x7f)]
    public async Task E15PhysicalPolicy(byte unsupported)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token=stop.Token;
        var data=new Catalog();
        var simulation=new Catalog();
        var model=simulation.Get("models","zeekr001-2024");
        model["extra"]!["AB05"]="0020";
        model["extra"]!["AB06"]="0030";
        data.Get("models","zeekr001-2024").Remove("scales");
        var car=new Vehicle(simulation,"zeekr001-2024");
        var endpoint=new IPEndPoint(IPAddress.Loopback,TestPorts.Get(39191));
        var normal=new Scenario(Announce:true,DelayMin:0,DelayMax:0);
        var server=new Server(endpoint,car,normal);
        ConcurrentQueue<(ushort Target,string Request)> scales=[];
        server.Truth=(ecu,req,answer)=>
        {
            if(req[0]!=0x24) return;
            scales.Enqueue((ecu,Convert.ToHexString(req)));
            if(req[2]==6 && answer is [0x7f,0x24,0x31]) answer[2]=unsupported;
        };
        var running=server.RunAsync(token);
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            using var trace=new TraceWriter(Path.Combine(dir.FullName,"test.jsonl"),endpoint.Address,endpoint.Address,0xe80,"sea");
            await using var link=TestTransport(data,trace,endpoint.Port);
            Task Run(Survey plan,bool consent=true)=>link.Investigate(plan,consent,dir.FullName,_=>{},token);
            var addresses=new Survey{Addresses=true,Items=[car.Gateway]};
            async Task Denied(string reason,bool consent=true) =>
                Assert.Equal(reason,(await Assert.ThrowsAsync<GuardViolation>(()=>Run(addresses,consent))).Message);
            await Denied("researchLink");
            await link.Connect(token);
            SetPeerMetadata(link,endpoint.Port);
            await Denied("researchConsent",false);
            await Run(addresses);
            Assert.Equal("responded",Assert.Single(addresses.Results).State);
            var first=new Survey{Target=car.Gateway,Items=[0xab05,0xab01,0xab06,0xab01],Cautious=false};
            await Run(first);
            Assert.Null(first.Results[0].Scaling);
            Assert.Equal("02",first.Results[1].Scaling);
            Assert.Null(first.Results[3].Scaling);
            await Run(new(){Target=car.Gateway,Items=[0xab01],Cautious=false});
            await Run(new(){Target=0x1635,Items=[0xab05],Cautious=false});
            Assert.Equal([(car.Gateway,"24AB05"),(car.Gateway,"24AB01"),(car.Gateway,"24AB06"),((ushort)0x1635,"24AB05")],scales.ToArray());
            server.Configure(normal with {LowVoltage=true});
            await Denied("researchVoltage");
            server.Configure(normal);
            model["by_module"]!["VDDM"]!["E36E"]="2000";
            await Denied("researchMoving");
            await Assert.ThrowsAsync<GuardViolation>(()=>Run(first));
            model["by_module"]!["VDDM"]!["E36E"]="0000";
            await link.Refresh(token);
            await link.DisposeAsync();
            await link.Connect(token);
            SetPeerMetadata(link,endpoint.Port);
            var again=new Survey{Target=car.Gateway,Items=[0xab01]};
            await Run(again);
            Assert.Equal("02",Assert.Single(again.Results).Scaling);
        }
        finally {stop.Cancel();await running;dir.Delete(true);}
    }

    [Fact]
    public async Task E20SupplyProtection()
    {
        var data=new Catalog();
        var model=data.Get("models","zeekr001-2024")["by_module"]!;
        model["VGM"]!.AsObject().Remove("DD02");
        var local=IPAddress.Loopback;
        var port=TestPorts.Get(39189);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token=stop.Token;
        var server=new Server(new(local,port),new Vehicle(data,"zeekr001-2024"),new(Announce:true,DelayMin:0,DelayMax:0));
        var running=server.RunAsync(token);
        using var trace=new TraceWriter(Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl"),local,local,0xe80,"sea");
        try
        {
            await using var link=TestTransport(data,trace,port);
            await link.Connect(token);
            List<Step> steps=[];
            link.Notify=steps.Add;
            foreach(int mv in new[]{12000,11999,11800,11799})
            {
                steps.Clear();
                model["BECM"]!["4947"]=mv.ToString("X4");
                await link.Refresh(token);
                Assert.Equal(mv/1000m,link.Status.Volts);
                Assert.Equal(mv<11800,link.Stop);
                Assert.Equal(mv<12000,steps.Contains(Step.Low)||steps.Contains(Step.Stopped));
            }
            await Assert.ThrowsAsync<InvalidOperationException>(()=>new LivePoll(link).Run(
                Parameter.List(data,true).Take(1),_=>Assert.Fail(),token));
        }
        finally {stop.Cancel();await running;}
    }
}
