using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Storage;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public class ConnectionTests
{
    private sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    private sealed class Cards : ICards
    {
        public IEnumerable<Card> Enumerate() =>
        [
            new("a","WiFi", false,true,new(IPAddress.Loopback, IPAddress.Loopback)),
            new("b","Ethernet",true,true,new(IPAddress.Parse("169.254.10.10"), IPAddress.Parse("255.255.0.0"))),
            new("c","USB",true,false,null)
        ];
    }
    [Fact]
    public void SelectAndProtect()
    {
        var cards = SystemCards.Visible(new Cards(), false);
        Assert.Equal(2, cards.Length);
        Assert.Equal(Link.Ready, cards[0].State(default));
        Assert.Equal(Link.Cable, cards[1].State(default));
        Assert.Equal(Link.Manual, (cards[1] with { Up = true }).State(TimeSpan.FromMinutes(1)));
        Assert.Equal(Link.Other, SystemCards.Visible(new Cards(), true).Last().State(default));
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName,"battery"));
            File.WriteAllText(Path.Combine(folder.FullName,"battery/thresholds.yaml"),
                """[{"id":"safe6","status":"experimental","source":"project","definition":{"warn_below_v":10,"stop_long_ops_below_v":9,"idle_seconds":601}}]""");
            bool warning = false;
            var data = new Catalog(folder.FullName);
            Assert.Equal(new Safety(12,11.8m,60), Safety.From(data,null,()=>warning=true));
            Assert.True(warning);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true,true)]
    [InlineData(false,true)]
    public async Task SpeedFirst(bool announce,bool live=false)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token=stop.Token;
        var data=new Catalog();
        var model=data.Get("models","zeekr001-2024");
        var speed=model["by_module"]!["VDDM"]!.AsObject();
        speed["E36E"]="2000";
        var car=new Vehicle(data,"zeekr001-2024");
        var ip=IPAddress.Loopback;
        int port=39172;
        var server=new Server(new(ip,port),car,new(Announce:announce,DelayMin:0,DelayMax:0));
        System.Collections.Concurrent.ConcurrentQueue<string> requests=[];
        server.Received=(_,bytes)=>requests.Enqueue(Convert.ToHexString(bytes));
        var task=server.RunAsync(token);
        try
        {
            using var trace=new TraceWriter(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".jsonl"),ip,ip,0xe80,"sea");
            await using var link=new Connection(data,"sea",SelectedAdapter.Find(ip),ip,trace,trace.Reject,
                new(12,11.8m,60),server.Port,delay:(_,ct)=>Task.Delay(50,ct));
            await link.Connect(token);
            Assert.Equal(["22E36E"],requests.ToArray());
            Assert.Equal(announce?car.Vin:"",link.Vin);
            if(live)
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                var resumed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                string? identity=null;
                link.Identified+=vin=>identity=vin;
                var selected=Parameter.List(data,false).Where(p=>p.Id is "vddm_speed" or "hv_soc")
                    .OrderByDescending(p=>p.Id=="vddm_speed");
                var work=new LivePoll(link).Run(selected,item=>{
                    if(item.Signal.Id=="vddm_speed")speed["E36E"]="0000";
                    if(item.Signal.Id=="hv_soc" && item.Reading.Status==ReadingStatus.Value)resumed.TrySetResult();
                },limit.Token);
                try
                {
                    await await Task.WhenAny(resumed.Task,work);
                    Assert.False(work.IsCompleted);
                    Assert.Equal(car.Vin,identity);
                    Assert.Equal(car.Vin,link.Vin);
                    Assert.Equal("22F190",requests.First(r=>r!="22E36E"));
                }
                finally {limit.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>work);}
                return;
            }
            speed.Remove("E36E");
            await link.Refresh(token);
            Assert.True(link.SpeedLost);
            speed["E36E"]="0000";
            await link.Refresh(token);
            Assert.All(requests,r=>Assert.Equal("22E36E",r));
            Assert.True(link.ConfirmStopped());
            await link.Refresh(token);
            Assert.Equal(car.Vin,link.Vin);
            Assert.Contains("22F190",requests);
            requests.Clear();
            model["vin"]="XXX001AW0RS000009";
            server.Disconnect();
            await Assert.ThrowsAsync<InvalidOperationException>(()=>link.Refresh(token));
            Assert.Equal(["22E36E","22F190"],requests.ToArray());
            Assert.False(link.Connected);
        }
        finally {stop.Cancel();await task;}
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task E08AndE09(bool recover)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = cancel.Token;
        var data = new Catalog();
        var car = new Vehicle(data,"zeekr001-2024");
        var local = IPAddress.Loopback;
        var server = new Server(new(local,39171),car,new(Announce:true,DelayMin:0,DelayMax:0,LowVoltage:true));
        var running = server.RunAsync(token);
        using var trace = new TraceWriter(Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath(),Guid.NewGuid()+".jsonl"),local,local,0xe80,"sea");
        var clock = new Clock();
        List<double> pauses = [];
        List<Step> steps = [];
        Connection Make() => new(data,"zeekr001-2024",SelectedAdapter.Find(local),local,trace,trace.Reject,
            Safety.From(data,null,()=>Assert.Fail()),server.Port,time:clock,delay:async (t,ct)=>{pauses.Add(t.TotalSeconds);await Task.Delay(50,ct);}) {Notify=steps.Add};
        try
        {
            await using var connection = Make();
            await connection.Connect(token);
            Assert.Equal(car.Vin,connection.Vin);
            Assert.True(connection.Stop);
            clock.Seconds=59;
            Assert.False(connection.Idle);
            clock.Seconds=60;
            Assert.True(connection.Idle);
            connection.Touch();
            Assert.False(connection.Idle);
            Assert.Equal(11.5m,connection.Status.Volts);
            await using var second = Make();
            await Assert.ThrowsAsync<RoutingRefused>(()=>second.Connect(token));
            Assert.Contains(Step.Busy,steps);
            server.Configure(new(Activation:recover ? (byte)16 : (byte)1));
            server.Disconnect();
            if (recover)
            {
                await connection.Refresh(token);
                Assert.False(connection.Stop);
                Assert.Equal(12.75m,connection.Status.Volts);
                Assert.Single(pauses);
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(()=>connection.Refresh(token));
                Assert.Equal([5d,5,10,10,10],pauses);
                Assert.Contains(Step.Failed,steps);
            }
        }
        finally { cancel.Cancel(); await running; }
    }
}
