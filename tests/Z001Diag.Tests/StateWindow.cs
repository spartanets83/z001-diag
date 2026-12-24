using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Reports;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    private sealed class Loopback : ICards
    {
        public IEnumerable<Card> Enumerate() => [new("sim", "ENET", true, true, SelectedAdapter.Find(IPAddress.Loopback))];
    }

    // rc.11, BAT-12…14: the window with the answers of the real car: self-checks, nameplate and two states compared.
    [AvaloniaFact]
    public async Task StatesOfTheRealCar()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var root = Directory.CreateTempSubdirectory();
        string fixture = Path.Combine(AppContext.BaseDirectory, "Traces", "car-2024-replay.json");
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true), 39140);
        var server = new Server(new(IPAddress.Loopback, 39140), new Vehicle(vm.Data, "zeekr001-2024"), new(DelayMin: 0, DelayMax: 0)) { Replay = new CarReplay(fixture) };
        var running = server.RunAsync(lifetime.Token);
        vm.SimulatorPort = server.Port;
        var window = new Shell(vm, new Loopback(), automatic: false);
        string Shown() => string.Join("\n", window.GetVisualDescendants().Select(c => c switch { TextBlock t => t.Text, TextBox b => b.Text, _ => null }).Where(x => x != null));
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online, vm.Warning);
            window.Navigate(6);
            window.UpdateLayout();
            Assert.Contains(vm.Text("selfTestNeedsCheck"), Shown());
            Assert.Contains(vm.Text("statesNeedTwo"), Shown());
            await vm.CaptureStateCommand.ExecuteAsync("parked");
            Assert.Equal("", vm.Warning);
            // The car wakes up: one identifier has another value now, one is refused.
            string file = Path.Combine(root.FullName, "ready.json");
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fixture))!;
            node["physical"]!["0x1695 224947"]![0]!["outcome"] = "62494777";
            node["physical"]!["0x1695 22DA04"]![0]!["outcome"] = "7F2222";
            File.WriteAllText(file, node.ToJsonString());
            server.Replay = new CarReplay(file);
            await vm.CaptureStateCommand.ExecuteAsync("ready");
            Assert.Equal("", vm.Warning);
            Assert.Equal(2, vm.StateShots.Count);
            var rows = StateReader.Compare(vm.StateShots);
            Assert.Equal(["4947", "DA04"], rows.Where(r => r.Kind == StateKind.Changed).Select(r => r.Did).Order());
            Assert.Equal(122, rows.Count);
            server.Replay = new CarReplay(fixture);
            // The complete check of this car is CarReplayTests; here its answers are enough.
            vm.Check = SelfTestTests.CarCheck("0x1695", "0x1601");
            await vm.BatteryCommand.ExecuteAsync(null);
            window.Navigate(6);
            window.UpdateLayout();
            string page = Shown();
            Assert.Contains(vm.Text("selftest_isolation"), page);
            Assert.Contains("P0AA8-01", page);
            Assert.Contains(vm.Text("nameplateTitle"), page);
            Assert.Contains("148", page);
            Assert.Contains(string.Format(vm.Text("statesResult"), 2, 0, 120), page);
            await Capture(window, vm, "states");
            // The cards are far below the first screen.
            if (Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is { } shots)
            {
                vm.Settings.Russian = true;
                (window.Width, window.Height) = (1280, 4600);
                vm.Save();
                window.UpdateLayout();
                await Task.Delay(170, lifetime.Token);
                using var frame = window.CaptureRenderedFrame();
                frame!.Save(Path.Combine(shots, "states-long.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            // The states travel with the archive; the anonymous one keeps no values.
            var token = lifetime.Token;
            var db = vm.Session!;
            var data = new SessionProjection(db, vm.Data, true, Disclosure.Full).Data;
            Assert.Equal(2, data.States!.Length);
            Assert.All(new SessionProjection(db, vm.Data, true, Disclosure.Anonymous).Data.States!, s => Assert.All(s.Values, v => Assert.All(v.Raw, raw => Assert.Equal("", raw))));
            using var zip = new MemoryStream();
            new SessionProjection(db, vm.Data, true, Disclosure.Full).Export(zip, "zip", db, vm.Data);
            zip.Position = 0;
            var library = new Library(Path.Combine(root.FullName, "copy"));
            using var copy = library.Open(SessionImport.Read(zip, library, vm.Data, token));
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(db.States<StateShot>()), System.Text.Json.JsonSerializer.Serialize(copy.States<StateShot>()));
            await vm.DisconnectCommand.ExecuteAsync(null);
            var trace = new TraceFile(vm.TracePath!);
            Assert.Empty(trace.Audit(vm.Data.Hazards, vm.Data.DriveSafe));
        }
        finally
        {
            await CloseWindow(window);
            lifetime.Cancel();
            await running;
            root.Delete(true);
        }
    }
}
