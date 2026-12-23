using System.Net;
using System.Text.Json.Nodes;
using Z001Diag.Cli;
using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

// Runs alone: the five-second limit of discovery is about the program, not about the other tests running next to it.
[Collection("ExclusivePorts")]
public sealed class CliTests
{
    [Fact]
    public async Task CliAndServerUseRealSockets()
    {
        var root = Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath();
        Directory.CreateDirectory(root);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var car = new Vehicle(new Catalog(), "zeekr001-2024");
        var server = new Server(new IPEndPoint(IPAddress.Loopback, 39186), car, new());
        var running = server.RunAsync(lifetime.Token);
        async Task<string> Invoke(bool success, params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await Commands.Run(args, output, error, lifetime.Token);
            Assert.True((exit == 0) == success, error.ToString() + output);
            return success ? output.ToString() : error.ToString();
        }
        try
        {
            string PathFor() => Path.Combine(root, Guid.NewGuid() + ".jsonl");
            var path = PathFor();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var discover = await Invoke(true, "discover", "--ip", "127.0.0.1", "--port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "--trace", path);
            Assert.True(timer.Elapsed.TotalSeconds <= 5, $"discover took {timer.Elapsed.TotalSeconds:0.0} s");
            Assert.Equal(car.Vin, (string?)JsonNode.Parse(discover)!["vin"]);
            Assert.Contains("62F190", await Invoke(true, "replay", "--file", path), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("violations", await Invoke(true, "audit", "--file", path));
            await Invoke(true, "export", "--file", path, "--output", path + ".pcapng");
            server.Configure(new(Announce: true, Pending: 2, DelayMin: 20, DelayMax: 20));
            Assert.Contains("61.262", await Invoke(true, "read", "--port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ecu", "BECM", "--did", "4801", "--trace", PathFor()));
            Assert.Contains("0AA61C", await Invoke(true, "dtc", "--sessions", root, "--port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ecu", "BECM", "--trace", PathFor()));
            Assert.Contains("read-only", await Invoke(false, "read", "--port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ecu", "ADCU", "--did", "EE13", "--trace", PathFor()));
            string modules = await Invoke(true, "identify", "--sessions", root, "--scope", "search", "--port", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--trace", PathFor());
            Assert.Contains("HUD", modules);
            Assert.Contains("no-response", modules);
            Assert.Contains(car.Vin, modules);
            Assert.Contains("Z001 Diag", await Invoke(true, "info", "--json"));
            Assert.Contains("Invalid", await Invoke(false, "read", "--unsafe", "true"));
        }
        finally { lifetime.Cancel(); await running; }
    }
}
