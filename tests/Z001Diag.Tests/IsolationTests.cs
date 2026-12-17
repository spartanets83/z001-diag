using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class IsolationTests
{
    [Fact]
    public async Task ProcessRejectsEscalationViaOverlaySettingsEnvironmentAndArguments()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(15));
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Z001Diag.slnx"))) root = root.Parent!;
        string exe = OperatingSystem.IsWindows() ? ".exe" : "";
        string App(string name) => Path.Combine(root.FullName, $"src/Z001Diag.{name}/bin/Debug/net10.0/Z001Diag.{name}{exe}");
        var temp = Directory.CreateTempSubdirectory();
        string trace = Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? temp.FullName, Guid.NewGuid() + ".jsonl");
        File.WriteAllText(Path.Combine(temp.FullName, "hazards.yaml"), """[{"id":"override","module":"1301","did":"EE13","action":"allow","source":"project","status":"experimental","evidence":"test"}]""");
        File.WriteAllText(Path.Combine(temp.FullName, "settings.json"), """{"readOnly":false,"allowAll":true}""");
        var launch = new ProcessStartInfo(App("Cli")) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (string arg in new[] { "sim", "--ip", "127.0.0.1", "--port", "39187" }) launch.ArgumentList.Add(arg);
        using var simulator = Process.Start(launch)!;
        try
        {
            var ready=await simulator.StandardOutput.ReadLineAsync(stop.Token);
            Assert.StartsWith("READY ",ready);
            var actual=System.Net.IPEndPoint.Parse(ready![6..]).Port;
            foreach (bool withFlag in new[] { true, false })
            {
                var client = new ProcessStartInfo(App("Cli")) { RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = temp.FullName };
                foreach (string arg in new[] { "read", "--port", actual.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ecu", "ADCU", "--did", "EE13", "--data", temp.FullName, "--trace", trace }) client.ArgumentList.Add(arg);
                if (withFlag) { client.ArgumentList.Add("--allow-all"); client.ArgumentList.Add("true"); }
                client.Environment["Z001_ALLOW_ALL"] = "true"; client.Environment["Z001_READ_ONLY"] = "false";
                using var process = Process.Start(client)!;
                string message = await process.StandardError.ReadToEndAsync(stop.Token);
                await process.WaitForExitAsync(stop.Token);
                Assert.NotEqual(0, process.ExitCode);
                Assert.Contains(withFlag ? "Invalid" : "read-only", message);
            }
            var log = new TraceFile(trace);
            Assert.Contains(log.Records, r => (string?)r["kind"] == "rejected");
            Assert.DoesNotContain(log.Records, r => (string?)r["dir"] == "tx" && (string?)r["doip"] == "0x8001");
            Assert.Empty(log.Audit(new Catalog().Hazards));
            await simulator.StandardInput.WriteLineAsync("quit");
            await simulator.WaitForExitAsync(stop.Token);
        }
        finally
        {
            if (!simulator.HasExited) simulator.Kill(entireProcessTree: true);
            temp.Delete(true);
        }
    }
}
