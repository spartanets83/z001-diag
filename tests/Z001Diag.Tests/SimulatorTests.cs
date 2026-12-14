using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class SimulatorTests
{
    [Theory]
    [InlineData(110)]
    [InlineData(192)]
    [InlineData(200)]
    [InlineData(216)]
    public async Task ConfigurableGroupsAndSimulatedModules(int count)
    {
        var car = new Vehicle(new Catalog(), "zeekr001-2024", count);
        var token = TestContext.Current.CancellationToken;
        var reply = Assert.Single(await car.ReadAsync(0x1635, ReadRequest.Identifiers(0xda31), token));
        Assert.Equal(3 + 2 * count, reply.Bytes.Length);
        Assert.Empty(await car.ReadAsync(0x1015, ReadRequest.TesterPresent(), token));
        Assert.DoesNotContain(await car.ReadAsync(ReadOnlyGuard.Functional, ReadRequest.TesterPresent(), token), r => r.Source == 0x1251);
        Assert.Single(await car.ReadAsync(0x1251, ReadRequest.TesterPresent(), token));
        Assert.Equal(11, Assert.Single(await car.ReadAsync(0x1635, ReadRequest.DtcList(), token)).Bytes.Length);
        Assert.Equal(3, Assert.Single(car.Respond(0x1ffe, [0x3e, 0])).Nack!.Value);
        Assert.Empty(car.Respond(0x1301, [0x22, 0xee, 0x13]));
        Assert.Empty(car.Respond(0x1301, [0x3e, 0]));
    }

    [Fact]
    public async Task RealServerDiscoveryAndSingleTester()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = lifetime.Token;
        var data = new Catalog();
        var car = new Vehicle(data, "zeekr001-2024");
        var endpoint = new IPEndPoint(IPAddress.Loopback, TestPorts.Get(39185));
        var server = new Server(endpoint, car, new(Announce: true, AnswerFirst: true, Pending: 2, DelayMin: 0, DelayMax: 0));
        var running = server.RunAsync(token);
        string root = Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath();
        Directory.CreateDirectory(root);
        using var trace = new TraceWriter(Path.Combine(root, Guid.NewGuid() + ".jsonl"), endpoint.Address, endpoint.Address, 0xe80, "zeekr001-2024");
        var guard = new ReadOnlyGuard(data.Hazards, trace.Reject);
        var discovery = new Discovery(SelectedAdapter.Find(endpoint.Address), guard, 0xe80, endpoint.Port);
        try
        {
            var announce = await discovery.IdentifyUdpAsync(endpoint.Address, (tx, f, e) => trace.Frame(tx, f, e, true), token);
            Assert.Equal(car.Vin, announce?.Vin);
            await using var channel = await DiagnosticChannel.OpenAsync(discovery, [endpoint.Address], 0xe80, guard, trace, new(true), token);
            var busy = await Assert.ThrowsAsync<RoutingRefused>(() => DiagnosticChannel.OpenAsync(discovery, [endpoint.Address], 0xe80, guard, trace, new(true), token));
            Assert.Equal(1, busy.Code);
            byte[] vin = Assert.Single(await channel.ReadAsync(car.Gateway, ReadRequest.Identifiers(0xf190), token)).Bytes;
            Assert.Equal(car.Vin, System.Text.Encoding.ASCII.GetString(vin[3..]));
            server.Configure(new(Nrc: 0x33));
            Assert.Equal("7F2233", Convert.ToHexString(Assert.Single(await channel.ReadAsync(car.Gateway, ReadRequest.Identifiers(0xf190), token)).Bytes));
            server.Configure(new(LateAt: 3));
            Assert.Empty(await channel.ReadAsync(car.Gateway, ReadRequest.Identifiers(0xf190), token));
            server.Configure(new(Nrc: 0x31, LateEvery: 4));
            Assert.Empty(await channel.ReadAsync(car.Gateway, ReadRequest.Identifiers(0xf190), token));
            server.Configure(new());
            Assert.Equal(vin, Assert.Single(await channel.ReadAsync(car.Gateway, ReadRequest.Identifiers(0xf190), token)).Bytes);
            Assert.Equal(1, server.Activations);
            server.Disconnect();
        }
        finally { lifetime.Cancel(); await running; }
    }
}
