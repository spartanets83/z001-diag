using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class StageThreeTests
{
    private sealed class TestClock : TimeProvider
    {
        public int Seconds;
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    [Fact]
    public void TimelineValues()
    {
        var clock = new TestClock();
        var data = new Catalog();
        var trip = new Timeline(data,"trip",clock);
        var discharge = new Timeline(data,"discharge",clock);
        Assert.Equal("0000",trip.Get(0x1601,"E36E"));
        clock.Seconds=7;
        Assert.Equal("2000",trip.Get(0x1601,"E36E"));
        Assert.Equal("41F4",trip.Get(0x1635,"4802"));
        Assert.Equal("2F",discharge.Get(0x1001,"DD02"));
        clock.Seconds=23;
        Assert.Equal("0000",trip.Get(0x1601,"E36E"));
        Assert.Equal("2E",discharge.Get(0x1001,"DD02"));
    }

    [Fact]
    public async Task E14E16MotionAndExtendedSession()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = lifetime.Token;
        var data = new Catalog();
        var car = new Vehicle(data,"zeekr001-2024");
        var endpoint = new IPEndPoint(IPAddress.Loopback,TestPorts.Get(39197));
        var server = new Server(endpoint,car,new(Announce:true,DelayMin:0,DelayMax:0));
        ConcurrentQueue<(double Time, string Uds)> requests = [];
        var clock = Stopwatch.StartNew();
        server.Received = (_,b) => requests.Enqueue((clock.Elapsed.TotalSeconds, Convert.ToHexString(b)));
        var running = server.RunAsync(token);
        var file = Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath(), Guid.NewGuid()+".jsonl");
        try
        {
            using var log = new TraceWriter(file,endpoint.Address,endpoint.Address,0xe80,"sea",true);
            await using var link = new Connection(data,"sea",SelectedAdapter.Find(endpoint.Address),endpoint.Address,
                log,log.Reject,new(12,11.8m,60),endpoint.Port);
            await link.Connect(token);
            await Assert.ThrowsAsync<GuardViolation>(() => link.BeginExtended(car.Gateway,false,true,token));
            await Assert.ThrowsAsync<GuardViolation>(() => link.BeginExtended(0x1fff,true,true,token));
            await Assert.ThrowsAsync<GuardViolation>(() => link.BeginExtended(car.Gateway,true,false,token));
            await link.BeginExtended(car.Gateway,true,true,token);
            var hidden = ReadRequest.Identifiers(0xab02);
            Assert.Equal("62AB020014",Convert.ToHexString(Assert.Single(await link.ReadAsync(car.Gateway,hidden,token)).Bytes));
            await Task.Delay(4400,token);
            await link.Driving(true);
            var keep = requests.Where(x => x.Uds=="3E00").ToArray();
            Assert.True(keep.Length>=2);
            Assert.InRange(keep[1].Time-keep[0].Time,1.6,2.4);
            Assert.Equal("1001",requests.Last().Uds);
            await Assert.ThrowsAsync<GuardViolation>(() => link.BeginExtended(car.Gateway,true,true,token));
            await Assert.ThrowsAsync<GuardViolation>(() => link.Signal("odometer",token));
            requests.Clear();
            for (int i=0;i<3;i++)
                foreach (var id in new[]{"hv_soc","pack_current","pack_voltage","low_volt_rail","vddm_speed"})
                    await link.Signal(id,token);
            Assert.Equal(15,requests.Count);
            foreach (var item in requests)
            {
                var window = requests.Where(x=>x.Time>=item.Time && x.Time<item.Time+1.0).ToList();
                Assert.True(window.Count<=10);
                Assert.True(window.Count(x=>x.Uds==item.Uds)<=2);
            }
            await link.Driving(false);
            Assert.Equal("7F227E",Convert.ToHexString(Assert.Single(await link.ReadAsync(car.Gateway,hidden,token)).Bytes));
            await link.BeginExtended(car.Gateway,true,true,token);
            var tripClock=new TestClock();
            car.Timeline=new Timeline(data,"trip",tripClock);
            tripClock.Seconds=7;
            await link.Refresh(token);
            Assert.True(link.Moving);
            Assert.Equal("1001",requests.Last().Uds);
            await Assert.ThrowsAsync<GuardViolation>(()=>link.ReadAsync(0x1251,ReadRequest.Identifiers(0xd110),token));
            tripClock.Seconds=25;
            await link.Refresh(token);
            Assert.False(link.Moving);
            await link.BeginExtended(car.Gateway,true,true,token);
            await link.DisposeAsync();
            Assert.Equal("1001",requests.Last().Uds);
            Assert.Empty(new TraceFile(file).Audit(data.Hazards,data.DriveSafe));
        }
        finally { lifetime.Cancel(); await running; }
    }
}
