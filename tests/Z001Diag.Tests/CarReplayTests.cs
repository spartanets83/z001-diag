using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

// Stage 7: the simulator answers as the real Zeekr 001 2024 did on 19.12.2026 (VIN and F18C masked in the fixture).
[Collection("ExclusivePorts")]
public sealed class CarReplayTests
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Traces", "car-2024-replay.json");
    private static string TraceName() => Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath(), Guid.NewGuid() + ".jsonl");

    [Fact]
    public void ReplayFollowsTheFixture()
    {
        var replay = new CarReplay(Fixture);
        Assert.Equal(48, replay.Present.Count);
        Assert.Equal("L6T79ZCE2RP000001", replay.Vin);
        Assert.Empty(replay.Next(0x1635, [0x22, 0x48, 0x01]));
        Assert.Equal((byte?)3, replay.Next(0x1674, [0x3e, 0])[0].Nack);
        Assert.Equal([0x7f, 0x22, 0x31], replay.Next(0x1695, [0x22, 0x48, 0x00])[0].Bytes);
        Assert.Equal([0x7f, 0x19, 0x12], replay.Next(0x1695, [0x19, 0x06, 0x0a, 0xa8, 0x01, 0xff])[0].Bytes);
        Assert.Equal("6248010167", Convert.ToHexString(replay.Next(0x1695, [0x22, 0x48, 0x01])[0].Bytes));
        Assert.Equal(48, replay.Next(ReadOnlyGuard.Functional, [0x3e, 0]).Count);
        Assert.StartsWith("62F18601F1904C36", Convert.ToHexString(replay.Next(0x1001, [0x22, 0xf1, 0x86, 0xf1, 0x90])[0].Bytes));
    }

    [Fact]
    public void PermanentListThatMirrorsSupportedIsRejected()
    {
        DtcEntry[] supported = [new("161A86", 0x50), new("504D11", 0x00)];
        Assert.True(FaultReader.Mirror([new("504D11", 0x00), new("161A86", 0x50)], supported));
        Assert.False(FaultReader.Mirror([new("161A86", 0x50)], supported));
        Assert.False(FaultReader.Mirror([], supported));
    }

    [Fact]
    public void StoredMirrorIsRepairedOnLoad()
    {
        var check = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        check.Modules.Add(new("0x1A01", "CEM", "body", "ok", 0xFF, 0xFF, 0xFF, ["161A86", "504D11"], 0xFF));
        check.Modules.Add(new("0x1C01", "SRS", "safety", "ok", 0xFF, 0xFF, 0xFF, ["406168", "406368"], 0xFF));
        check.Codes.Add(new("0x1A01", "CEM", "161A86", 0x50, 0xFF, 0x50, 0xFF, ["incomplete", "permanent"]));
        check.Codes.Add(new("0x1A01", "CEM", "504D11", 0x00, 0xFF, 0x00, 0xFF, ["permanent"]));
        check.Codes.Add(new("0x1C01", "SRS", "406168", 0x08, 0xFF, 0x08, 0xFF, ["confirmed", "permanent"]));
        Assert.Equal(3, check.Faults);
        check.DropMirroredPermanent();
        Assert.Equal(1, check.Faults);
        Assert.True(check.Codes[2].Permanent);
        Assert.DoesNotContain(check.Codes.Take(2), c => c.Permanent || c.Categories.Contains("permanent"));
        Assert.Equal(2, check.NotTested);
    }

    [Fact]
    public void PartNumbersAndBlankIdentifiers()
    {
        Assert.Equal("6608141739 A", PartNumbers.Decode(Convert.FromHexString("6608141739202041")));
        Assert.Equal("6608109226 A", PartNumbers.Decode(Convert.FromHexString("66081092262041")));
        Assert.Null(PartNumbers.Decode(Convert.FromHexString("0000000000000000")));
        Assert.Null(PartNumbers.Decode(Convert.FromHexString("4C365437395A4345")));
        Assert.Equal("6608745858 C, 6608157440 A", PartNumbers.List(Convert.FromHexString("02" + "6608745858202043" + "6608157440202041")));
        Assert.Null(PartNumbers.List(Convert.FromHexString("050000000000000000")));
        Assert.False(PartNumbers.Written("0000000000000000000000000000000000"));
        Assert.False(PartNumbers.Written("FFFFFFFFFF"));
        Assert.True(PartNumbers.Written("4C365437395A4345325250303030303031"));
        var data = new Catalog();
        var odometer = data.Get("signals", "odometer");
        Assert.Equal(19628m, Decoder.Decode(Decoder.ForModule(odometer, "0x1011"), Convert.FromHexString("AC4C00")).Value);
        Assert.Equal(19628m, Decoder.Decode(Decoder.ForModule(odometer, "0x1001"), Convert.FromHexString("004CAC")).Value);
        Assert.Equal("Неизвестный блок", ModuleNames.Title(data, "0x1ABC", "0x1ABC", true));
        Assert.StartsWith("BMU · ", ModuleNames.Title(data, "BMU", "0x1695", true));
    }

    [Fact]
    public async Task FullCheckAsTheCarAnswered()
    {
        var data = new Catalog();
        var local = IPAddress.Loopback;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var server = new Server(new(local, 39131), new Vehicle(data, "zeekr001-2024"), new(DelayMin: 0, DelayMax: 0)) { Replay = new CarReplay(Fixture) };
        var running = server.RunAsync(lifetime.Token);
        string file = TraceName();
        try
        {
            var token = lifetime.Token;
            Passport passport;
            Inspection inspection;
            BatterySnapshot shot;
            using (var trace = new TraceWriter(file, local, local, 0xe80, "zeekr001-2024"))
            {
                await using var link = new Connection(data, "zeekr001-2024", SelectedAdapter.Find(local), local, trace, trace.Reject,
                    new(12, 11.8m, 60), server.Port);
                await link.Connect(token);
                Assert.Equal("L6T79ZCE2RP000001", link.Vin);
                inspection = new Inspection(data, link, link.Vin, link.Gateway) { Reader = new FaultReader(data, link) };
                passport = await inspection.Run(true, token);
                shot = await new BatteryReader(data, link).Capture(token);
                Assert.False(link.Present(0x1635));
                Assert.True(link.Present(0x1695));
                Assert.Equal(0x1695, link.Resolve(0x1635));
            }
            // Profile from the VIN, modules of the 2024 car, battery at BMU 0x1695.
            Assert.Equal("zeekr001-2024", passport.Profile);
            Assert.Equal(48, passport.Blocks);
            Assert.Contains("wmi", passport.Reasons);
            Assert.Null(passport.Software);
            Assert.Equal("19628", passport.Odometer);
            var modules = inspection.Modules.ToDictionary(m => m.Address);
            Assert.Equal(("BMU", "responded"), (modules["0x1695"].Name, modules["0x1695"].Status));
            Assert.Equal("not-equipped", modules["0x1635"].Status);
            Assert.DoesNotContain(inspection.Modules, m => m.Status == "unknown");
            Assert.DoesNotContain(inspection.Modules, m => m.Foreign);
            // Faults: 31 confirmed (15 active), 11 history only; CEM 0x19 0x15 mirrors 0x19 0x0A and is not "permanent".
            var check = inspection.Check!;
            // Second trip: 0x1306 B1185-2F and the steering twin 0x1676 add 3 confirmed faults.
            Assert.Equal(34, check.Faults);
            Assert.Equal(15, check.Count("active"));
            Assert.Equal(11, check.HistoryOnly);
            Assert.DoesNotContain(check.Codes, c => c.Permanent);
            Assert.Equal(34, passport.Errors);
            Assert.Equal("complete", check.State);
            Assert.Equal("unsupported", check.Modules.Single(m => m.Address == "0x1692").State);
            Assert.Equal(186, passport.Groups);
            Assert.Contains("groups", passport.Reasons);
            Assert.Contains(check.Modules, m => m.Address == "0x1695");
            // Identification: odometer of TCAM little-endian, part numbers decoded.
            Assert.Equal("19628", inspection.Fields.Last(f => f.Address == "0x1011" && f.Did == "DD01").Value);
            Assert.Equal("6608141739 A", inspection.Fields.Last(f => f.Address == "0x1001" && f.Did == "F1A0").Value);
            Assert.StartsWith("6608745858 C, 6608157440 A", inspection.Fields.Last(f => f.Address == "0x1001" && f.Did == "F1AE").Value);
            // Battery of the 2024 car at BMU 0x1695 with its own scaling; 12 V of CEM scaled 0.1 V.
            Assert.Equal(("1695", "Value"), (shot.Fields["hv_soc"].Address, shot.Fields["hv_soc"].Status));
            Assert.Equal(35.9m, shot.Number("hv_soc"));
            Assert.Equal(686.5m, shot.Number("pack_voltage"));
            Assert.Equal(2.3m, shot.Number("pack_current"));
            Assert.Equal(186, shot.Cells!.Length);
            Assert.InRange(shot.Range!.Min, 3.6m, 3.7m);
            Assert.Equal(3.687m, shot.Number("cell_max_v"));
            Assert.Equal(134m, shot.Number("cell_min_index"));
            Assert.Equal("NRC 31", shot.Fields["pack_temperatures"].Status);
            Assert.Equal(14.3m, shot.Number("cem_voltage"));
            Assert.Equal(14.25m, shot.Number("lv_sensor"));
            // Trip 3: the BMS reports SOH, the rated cell capacity and the capacity of every cell.
            Assert.Equal(99.33m, shot.Number("bms_soh"));
            Assert.Equal(148.5m, shot.Number("cell_rated_ah"));
            Assert.Equal(147.99m, shot.Number("cell_capacity_mean"));
            Assert.Equal((147.51m, 127m), (shot.Number("cell_capacity_min"), shot.Number("cell_capacity_min_index")));
            Assert.Equal((148.37m, 169m), (shot.Number("cell_capacity_max"), shot.Number("cell_capacity_max_index")));
            Assert.Equal(186, shot.Fields["cell_capacities"].Array!.Length);
            Assert.Equal(147.51m, shot.Fields["cell_capacities"].Array!.Min());
            var text = new SummaryText(k => k, (v, f) => v?.ToString(f, System.Globalization.CultureInfo.InvariantCulture) ?? "-", u => u);
            var hv = BatterySummary.HighVoltage(shot, null, 100, check.Codes, text)!;
            Assert.Equal("sumVerdictNew", hv.Verdict);
            Assert.Equal(Grade.Normal, hv.Level);
            Assert.Equal(("99.33 %", Grade.Normal, "sumSourceBms"), hv.Rows.Where(r => r.Label == "sumSoh").Select(r => (r.Value, r.Level, r.Note)).Single());
            Assert.StartsWith("#127", hv.Rows.Single(r => r.Label == "sumWeakest").Value);
            Assert.Contains("99.3 kWh", hv.Rows.Single(r => r.Label == "sumCapacity").Value);
            Assert.Equal("sumNoFaults", hv.Rows.Single(r => r.Label == "sumFaults").Value);
            var lv = BatterySummary.LowVoltage(shot, check.Codes, text)!;
            Assert.Equal("sumLvVerdictCharging", lv.Verdict);
            var frames = new TraceFile(file).Records.Where(r => (string?)r["kind"] == "frame" && (string?)r["dir"] == "tx").ToList();
            // Only the drive-safe signals are tried at 0x1635 on connect, before the module survey shows it silent.
            var silent = frames.Where(r => ((string?)r["uds"])?.StartsWith("22", StringComparison.Ordinal) == true &&
                (string?)r["ta"] is "0x1635" or "0x1650").Select(r => (string)r["uds"]!).ToList();
            Assert.All(silent, uds => Assert.Contains(uds, new[] { "224801", "224802", "22497C", "224947" }));
            Assert.DoesNotContain(frames, r => (string?)r["uds"] == "22DA31" && (string?)r["ta"] == "0x1635");
            Assert.Contains(frames, r => (string?)r["uds"] == "22DA31" && (string?)r["ta"] == "0x1695");
            Assert.Contains(frames, r => (string?)r["uds"] == "1902FF" && (string?)r["ta"] == "0x1695");
        }
        finally
        {
            lifetime.Cancel();
            await running;
        }
    }

    [Fact]
    public async Task BatteryRightAfterConnect()
    {
        // Trip 3: "measure capacity" pressed right after connecting read the absent BECM 0x1635 until ten silent cycles.
        // Now the module with an alternate is asked once with TesterPresent and the BMU 0x1695 is read at once.
        var data = new Catalog();
        var local = IPAddress.Loopback;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var server = new Server(new(local, 39134), new Vehicle(data, "zeekr001-2024"), new(DelayMin: 0, DelayMax: 0)) { Replay = new CarReplay(Fixture) };
        var running = server.RunAsync(lifetime.Token);
        string file = TraceName();
        try
        {
            var token = lifetime.Token;
            using (var trace = new TraceWriter(file, local, local, 0xe80, "zeekr001-2024"))
            {
                await using var link = new Connection(data, "zeekr001-2024", SelectedAdapter.Find(local), local, trace, trace.Reject,
                    new(12, 11.8m, 60), server.Port);
                await link.Connect(token);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var shot = await new BatteryReader(data, link).Capture(token, only: BatteryHealth.Channels);
                Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), timer.Elapsed.ToString());
                Assert.False(link.Present(0x1635));
                Assert.True(link.Present(0x1695));
                Assert.NotNull(BatteryHealth.Point(shot));
                Assert.Equal("1695", shot.Fields["cell_soc_avg"].Address);
            }
            var frames = new TraceFile(file).Records.Where(r => (string?)r["kind"] == "frame" && (string?)r["dir"] == "tx").ToList();
            Assert.Single(frames, r => (string?)r["uds"] == "3E00" && (string?)r["ta"] == "0x1635");
            Assert.DoesNotContain(frames, r => (string?)r["uds"] is "22DA19" or "22EE13" && (string?)r["ta"] == "0x1635");
        }
        finally
        {
            lifetime.Cancel();
            await running;
        }
    }

    [Fact]
    public void TraceReadWhileWritten()
    {
        // Trip 3: a report made while connected opened the trace the writer still holds. The trace is read with
        // read/write sharing, and the writer's last, unterminated line is left out until it is complete.
        string file = TraceName();
        var local = IPAddress.Loopback;
        using (var trace = new TraceWriter(file, local, local, 0xe80, "zeekr001-2024"))
        {
            trace.Operation(true);
            trace.Frame(true, ReadRequest.TesterPresent().ToFrame(0xe80, 0x1001), new(local, 13400), false);
            trace.Operation(false);
        }
        // The same sharing as TraceWriter: others may only read. On Windows File.ReadLines failed here.
        using var writer = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
        writer.Write("{\"v\":1,\"kind\":\"fra"u8);
        writer.Flush();
        var open = new TraceFile(file);
        Assert.Equal("session", (string?)open.Header["kind"]);
        Assert.Single(open.Records, r => (string?)r["kind"] == "frame");
    }

    [Fact]
    public void Bmu1695Scaling()
    {
        var data = new Catalog();
        decimal? Value(string id, string raw) =>
            Decoder.Decode(Decoder.ForModule(data.Get("signals", id), "0x1695"), Convert.FromHexString(raw)).Value as decimal?;
        Assert.Equal(36.2m, Value("hv_soc", "016A"));
        Assert.Equal(2.3m, Value("pack_current", "7547"));
        Assert.Equal(686.5m, Value("pack_voltage", "1AD1"));
        Assert.Equal(167.6095m, Value("discharge_power_limit_kw", "0019933F"));
        Assert.Equal(61.262m, Decoder.Decode(data.Get("signals", "hv_soc"), Convert.FromHexString("77A7")).Value);
        var cells = Decoder.Decode(Decoder.ForModule(data.Get("signals", "cell_group_voltages"), "1695"),
            Convert.FromHexString(string.Concat(Enumerable.Repeat("0E56", 186)) + string.Concat(Enumerable.Repeat("0000", 24))));
        Assert.Equal(186, Assert.IsType<List<object?>>(cells.Value).Count);
        Assert.Equal(3000, DiagnosticChannel.ResponseTimeout(ReadRequest.DtcList(0xff), false, 1000));
        Assert.Equal(1000, DiagnosticChannel.ResponseTimeout(ReadRequest.Identifiers(0x4801), false, 1000));
        Assert.Equal(2500, DiagnosticChannel.ResponseTimeout(ReadRequest.Identifiers(0x4837), true, 2500));
    }

    [Fact]
    public async Task SlowAnswersAreKept()
    {
        // The 2024 car answered 0x19 0x0A lists after 1.05–1.71 s and a 0.4 kB research read after 0.68 s.
        var data = new Catalog();
        var car = new Vehicle(data, "zeekr001-2024");
        var local = IPAddress.Loopback;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var slow = new HashSet<string> { "190A", "22AB01" };
        var server = new Server(new(local, 39132), car, new(Announce: true, DelayMin: 0, DelayMax: 0))
        {
            DelayOnce = uds => slow.Remove(Convert.ToHexString(uds))
        };
        var running = server.RunAsync(lifetime.Token);
        string file = TraceName();
        try
        {
            var token = lifetime.Token;
            using var trace = new TraceWriter(file, local, local, 0xe80, "zeekr001-2024");
            await using var link = new Connection(data, "zeekr001-2024", SelectedAdapter.Find(local), local, trace, trace.Reject,
                new(12, 11.8m, 60), server.Port);
            await link.Connect(token);
            var check = new FaultCheck(1, car.Vin, "zeekr001-2024", DateTime.UtcNow);
            await new FaultReader(data, link).Scan(check, [new("BECM", "0x1635", "responded", true, false)], token);
            Assert.Equal("ok", check.Modules.Single().State);
            var root = Directory.CreateTempSubdirectory();
            var plan = new Survey { Target = car.Gateway, Items = [.. Enumerable.Range(0xab10, 9).Select(i => (ushort)i), 0xab01] };
            await link.Investigate(plan, true, root.FullName, _ => { }, token);
            Assert.Equal(10, plan.Results.Count);
            Assert.All(plan.Results.Take(9), r => Assert.Equal("NRC 31", r.State));
            Assert.Equal("responded", plan.Results[9].State);
            Assert.Empty(slow);
            root.Delete(true);
        }
        finally
        {
            lifetime.Cancel();
            await running;
        }
    }

    [Fact]
    public void CapacityFromCellSocAndCounters()
    {
        // Second trip, parked with climate on: cell SOC (DA19) against the discharge counter (EE13), charge counter flat.
        var t = new DateTime(2026, 12, 19, 15, 53, 42, DateTimeKind.Utc);
        CapacityPoint[] points = [new(t, 38.908576m, 11539.658m - 11468.13m, 2.3m), new(t.AddSeconds(101), 38.864704m, 11539.718m - 11468.13m, 2.3m),
            new(t.AddSeconds(512), 38.690548m, 11539.988m - 11468.13m, 2.1m)];
        var nominal = BatteryHealth.Nominal(100m, 186);
        Assert.Equal((143.4m, 149.3m), nominal);
        var estimate = BatteryHealth.Estimate(points, nominal)!;
        Assert.InRange(estimate.Ah, 140m, 160m);
        Assert.InRange(estimate.Health!.Value, 95m, 110m);
        Assert.True(estimate.Error > 0);
        Assert.Null(BatteryHealth.Estimate(points.Take(2).ToList(), nominal));
        Assert.Null(BatteryHealth.Estimate([points[0], points[0] with { At = t.AddSeconds(5) }, points[0] with { At = t.AddSeconds(9) }], nominal));
    }

    private static BatterySnapshot HealthSnapshot()
    {
        var at = DateTime.UtcNow;
        PackValue V(string id, string did, decimal? number = null, decimal[]? array = null) =>
            new(id, "1695", did, "00", at, "car-2024-12-19", "Value", "", number, array);
        var shot = new BatterySnapshot(at, []);
        foreach (var v in new[] { V("pack_voltage", "497C", 686.5m), V("pack_current", "4802", 2.3m), V("hv_soc", "4801", 36.2m),
            V("cell_soc_avg", "DA19", 38.908576m), V("cell_soc_min", "DA18", 38.002972m), V("cell_soc_max", "DA17", 39.814272m),
            V("cell_soc_min_index", "DA18", 134), V("cell_soc_max_index", "DA17", 29), V("cell_min_v", "4908", 3.679m), V("cell_max_v", "4907", 3.687m),
            V("cell_min_index", "4908", 134), V("cell_max_index", "4907", 1), V("cell_v_mean", "DA1D", 3.685m),
            V("discharge_counter", "EE13", 11539658m), V("charge_counter", "EE14", 11468130m),
            V("cell_group_voltages", "DA31", array: [.. Enumerable.Repeat(3.668m, 185), 3.660m]),
            V("cell_soh", "480E", array: [.. Enumerable.Repeat(99.6m, 185), 99.34m]) })
            shot.Fields[v.Id] = v;
        return shot;
    }

    [Fact]
    public void HealthFiguresFromSnapshot()
    {
        var shot = HealthSnapshot();
        var candidate = BatteryHealth.Candidate(shot)!;
        Assert.Equal((99.34m, 186, "480E"), (candidate.Min, candidate.Cells, candidate.Did));
        var balance = BatteryHealth.Balance(shot);
        Assert.Equal(8m, balance.SpreadMv);
        Assert.Equal((134, 1, 134, 29), (balance.LowVoltageCell, balance.HighVoltageCell, balance.LowSocCell, balance.HighSocCell));
        var load = BatteryHealth.Load(shot, 150m, 686.5m)!;
        Assert.Equal(76.9m, load.Cycles);
        Assert.Equal(7922m, load.EnergyKwh);
    }

    [AvaloniaFact]
    public void HealthPageShowsCapacityAndBalance()
    {
        var root = Directory.CreateTempSubdirectory();
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true));
        var window = new Shell(vm, null, false) { Width = 1280, Height = 720 };
        window.Show();
        vm.AcceptCommand.Execute(null);
        vm.Settings.Russian = true;
        vm.Battery = HealthSnapshot();
        vm.Capacity = new(DateTime.UtcNow, 151.4m, 3.1m, 0.218m, 0.33m, 3, 143.4m, 149.5m);
        window.Navigate(6);
        window.UpdateLayout();
        var text = string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));
        Assert.Contains("151,4", text);
        Assert.Contains("99,34", text);
        Assert.Contains("#134", text);
        window.Close();
    }

    [AvaloniaFact]
    public void ConclusionsAndMeaningsAreShown()
    {
        // Trip 3: conclusions for both batteries right after a check, and the meaning of every code in the list.
        var root = Directory.CreateTempSubdirectory();
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true));
        var window = new Shell(vm, null, false) { Width = 1280, Height = 1800 };
        window.Show();
        vm.AcceptCommand.Execute(null);
        vm.Settings.Russian = true;
        var shot = HealthSnapshot();
        var at = shot.At;
        PackValue V(string id, string did, decimal number, string address = "1695") => new(id, address, did, "00", at, "car-2024-12-19", "Value", "", number);
        foreach (var v in new[] { V("bms_soh", "489A", 99.33m), V("cell_rated_ah", "DA04", 148.5m), V("cell_capacity_mean", "DA06", 147.99m),
            V("cell_capacity_min", "496A", 147.51m), V("cell_capacity_min_index", "496A", 127), V("cell_capacity_max", "4969", 148.37m),
            V("cell_capacity_max_index", "4969", 169), V("cem_voltage", "DD02", 12.5m, "1A01") })
            shot.Fields[v.Id] = v;
        shot.Fields["cell_capacities"] = new("cell_capacities", "1695", "4982", "00", at, "car-2024-12-19", "Value", " Ah", null,
            [.. Enumerable.Repeat(147.99m, 184), 147.51m, 148.37m]);
        vm.Battery = shot;
        var check = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        check.Codes.Add(new("0x1015", "WAM", DtcBook.Hex("B1B36-92"), 0x28, 0xFF, null, null, ["confirmed"]));
        check.Codes.Add(new("0x1301", "ADCU", DtcBook.Hex("U1107-83"), 0x2F, 0xFF, null, null, ["active", "confirmed"]));
        check.Codes.Add(new("0x1301", "ADCU", DtcBook.Hex("U144D-83"), 0x2F, 0xFF, null, null, ["active", "confirmed"]));
        check.Codes.Add(new("0x1A01", "CEM", DtcBook.Hex("U1022-68"), 0x2F, 0xFF, null, null, ["active", "confirmed"]));
        check.Codes.Add(new("0x1601", "VDDM", DtcBook.Hex("P0D27-01"), 0x20, 0xFF, null, null, ["history"]));
        vm.Check = check;
        string Text() => string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));
        foreach (int page in new[] { 1, 6 })
        {
            window.Navigate(page);
            window.UpdateLayout();
            var box = window.GetVisualDescendants().OfType<StackPanel>().Single(b => b.Name == "BatteryConclusions");
            Assert.NotNull(box);
            var text = Text();
            Assert.Contains("Батарея почти как новая: износ около 0,7 %.", text);
            Assert.Contains("99,33 %", text);
            Assert.Contains("#127", text);
            Assert.Contains("148,50", text);
            Assert.Contains("АКБ 12 В частично разряжена", text);
            Save(window, $"conclusions-{page}");
        }
        window.Navigate(3);
        window.UpdateLayout();
        var list = Text();
        Save(window, "fault-meanings");
        Assert.Contains("Ультразвуковой датчик парковки: передний угловой правый — Неверная работа или характеристики", list);
        // The Zeekr 001 2021-2023 table: the same module, and a code the 2024 table does not name.
        Assert.Contains("Прерывание связи с передним радаром (FLR) — Неверная защитная сумма сигнала", list);
        Assert.Contains("Ток покоя блока слишком высокий, хотя сетевая связь не запрошена — Информация о событии", list);
        Assert.Contains("Сеть и связь: код производителя, публичной расшифровки нет — Неверная защитная сумма сигнала", list);
        Assert.Contains("Бортовое зарядное устройство: слишком низкое входное напряжение — Электрическая неисправность", list);
        window.Close();
        root.Delete(true);
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is not string dir) return;
        Directory.CreateDirectory(dir);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task LongFaultListScrollsWithoutFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true));
        var window = new Shell(vm, null, false) { Width = 1280, Height = 720 };
        window.Show();
        vm.AcceptCommand.Execute(null);
        var check = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        for (int i = 0; i < 1400; i++)
        {
            byte status = i % 40 == 0 ? (byte)0x2F : i % 41 == 0 ? (byte)0x20 : (byte)0x50;
            string[] categories = status switch { 0x2F => ["active", "confirmed"], 0x20 => ["history"], _ => ["incomplete"] };
            check.Codes.Add(new($"0x{0x1000 + i % 48:X4}", "M" + i % 48, $"{0x900000 + i:X6}", status, 0xFF, null, null, categories));
        }
        vm.Check = check;
        foreach (bool untested in new[] { false, true })
        {
            window.Navigate(3);
            window.UpdateLayout();
            if (untested)
            {
                var box = window.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "UntestedFaults");
                box.IsChecked = true;
                window.UpdateLayout();
            }
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "FaultList");
            Assert.Equal(untested ? 1400 : check.Faults + check.HistoryOnly, list.ItemCount);
            for (int i = 0; i < list.ItemCount; i += 7) list.SelectedIndex = i;
            list.SelectedIndex = list.ItemCount - 1;
            window.UpdateLayout();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        window.Close();
    }
}
