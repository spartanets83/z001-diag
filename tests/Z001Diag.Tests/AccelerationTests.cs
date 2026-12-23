using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

// rc.11, LIVE-07/LIVE-08: current and voltage of the 2024 battery module 0x1695 in one request, also while driving.
public sealed class AccelerationTests
{
    /// <summary>The 2024 car: no BECM 0x1635, the same signals at BMU 0x1695.</summary>
    private static (Catalog Data, Vehicle Car) Modern(MultiRead read = MultiRead.Iso)
    {
        var simulation = new Catalog();
        var model = simulation.Get("models", "zeekr001-2024");
        model["sleeping"]!.AsArray().Add("BECM");
        model["additional"]!.AsArray().Add("BMU");
        model["by_module"]!["BMU"] = new System.Text.Json.Nodes.JsonObject { ["4801"] = "0167", ["4802"] = "0017", ["497C"] = "1AD1", ["4947"] = "3A98" };
        var car = new Vehicle(simulation, "zeekr001-2024");
        car.Reads["BMU"] = read;
        return (simulation, car);
    }

    [Fact]
    public void AlternateModuleIsDriveSafeForTheSameSignalsOnly()
    {
        var data = new Catalog();
        foreach (ushort did in new ushort[] { 0x4801, 0x4802, 0x497c })
        {
            Assert.Contains(((ushort)0x1635, did), data.DriveSafe);
            Assert.Contains(((ushort)0x1695, did), data.DriveSafe);
        }
        Assert.All(data.DriveSafe.Where(x => x.Target == 0x1695), x => Assert.Contains(((ushort)0x1635, x.Did), data.DriveSafe));
        Assert.DoesNotContain(data.DriveSafe, x => x.Did is 0x4980 or 0xda31);
    }

    [Theory]
    [InlineData(MultiRead.Iso, true, 39141)]
    [InlineData(MultiRead.Reject, false, 39142)]
    [InlineData(MultiRead.FirstOnly, false, 39143)]
    public async Task CurrentAndVoltageTogetherWhileDriving(MultiRead read, bool combined, int port)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(40));
        var token = stop.Token;
        var data = new Catalog();
        var (simulation, car) = Modern(read);
        var speed = simulation.Get("models", "zeekr001-2024")["by_module"]!["VDDM"]!.AsObject();
        var endpoint = new IPEndPoint(IPAddress.Loopback, port);
        var server = new Server(endpoint, car, new(Announce: true, DelayMin: 0, DelayMax: 0));
        ConcurrentQueue<(ushort Target, string Uds)> seen = [];
        server.Truth = (target, request, _) => seen.Enqueue((target, Convert.ToHexString(request)));
        var running = server.RunAsync(token);
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            using (var trace = new TraceWriter(file, endpoint.Address, endpoint.Address, 0xe80, "zeekr001-2024"))
            {
                await using var link = new Connection(data, "zeekr001-2024", SelectedAdapter.Find(endpoint.Address), endpoint.Address, trace, trace.Reject, new(12, 11.8m, 60), port);
                await link.Connect(token);
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                ConcurrentQueue<Observation> samples = [];
                var names = data.Get("live", "demo")["accel"]!.AsArray().Select(n => n!.ToString()).ToArray();
                Assert.Equal(["pack_current", "pack_voltage", "vddm_speed", "hv_soc"], names);
                var poll = new LivePoll(link) { Together = true };
                var work = poll.Run(names.Select(n => Parameter.List(data, false).Single(p => p.Id == n)), samples.Enqueue, cancel.Token);
                async Task Until(Func<bool> test)
                {
                    while (!test()) { if (work.IsCompleted) await work; await Task.Delay(20, token); }
                }
                int Count(string id) => samples.Count(s => s.Signal.Id == id && s.Reading.Status == ReadingStatus.Value);
                await Until(() => Count("pack_current") >= 4 && Count("pack_voltage") >= 4);
                Assert.Equal(combined, poll.Combined);
                // The car starts to move: only the identifiers read while it stood still go on.
                speed["E36E"] = "2000";
                await Until(() => link.Moving);
                samples.Clear();
                seen.Clear();
                await Until(() => Count("pack_current") >= 3 && Count("pack_voltage") >= 3);
                Assert.True(link.Moving);
                var asked = seen.Where(x => x.Target == 0x1695).Select(x => x.Uds).ToArray();
                Assert.NotEmpty(asked);
                if (combined)
                {
                    Assert.All(asked, uds => Assert.True(uds.Length > 6, uds));
                    // One answer, one moment: the pair can be used for the internal resistance.
                    var current = samples.Where(s => s.Signal.Id == "pack_current").Select(s => s.At).ToHashSet();
                    Assert.All(samples.Where(s => s.Signal.Id == "pack_voltage"), s => Assert.Contains(s.At, current));
                }
                else Assert.All(asked, uds => Assert.Equal(6, uds.Length));
                Assert.DoesNotContain(seen, x => x.Target == 0x1635);
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
            }
            Assert.Empty(new TraceFile(file).Audit(data.Hazards, data.DriveSafe));
        }
        finally
        {
            stop.Cancel();
            await running;
            File.Delete(file);
        }
    }

    [Fact]
    public async Task StatesAreNotReadWhileMovingOrFromAnotherModule()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(40));
        var token = stop.Token;
        var data = new Catalog();
        var simulation = new Catalog();
        var speed = simulation.Get("models", "zeekr001-2024")["by_module"]!["VDDM"]!.AsObject();
        var endpoint = new IPEndPoint(IPAddress.Loopback, 39144);
        var server = new Server(endpoint, new Vehicle(simulation, "zeekr001-2024"), new(Announce: true, DelayMin: 0, DelayMax: 0));
        ConcurrentQueue<ushort> asked = [];
        server.Truth = (target, request, _) => { if (request[0] == 0x22) asked.Enqueue(target); };
        var running = server.RunAsync(token);
        try
        {
            using var trace = new TraceWriter(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl"), endpoint.Address, endpoint.Address, 0xe80, "zeekr001-2024");
            await using var link = new Connection(data, "zeekr001-2024", SelectedAdapter.Find(endpoint.Address), endpoint.Address, trace, trace.Reject, new(12, 11.8m, 60), 39144);
            await link.Connect(token);
            var reader = new StateReader(data, link);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.Capture("flying", token));
            Assert.Equal(StateReader.Unsupported, (await Assert.ThrowsAsync<InvalidOperationException>(() => reader.Capture("parked", token))).Message);
            Assert.DoesNotContain((ushort)0x1695, asked);
            speed["E36E"] = "2000";
            await Assert.ThrowsAsync<GuardViolation>(() => reader.Capture("parked", token));
        }
        finally
        {
            stop.Cancel();
            await running;
        }
    }
}
