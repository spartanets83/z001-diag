using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

// Stage 7: pre-purchase report, changes since the previous check, charging summary, 12 V card.
[Collection("ExclusivePorts")]
public sealed class PurchaseTests
{
    private static EnergyRecord Energy(decimal soh, decimal weakest, decimal volts, decimal capacity)
    {
        var at = DateTime.UtcNow;
        var shot = new BatterySnapshot(at, []);
        shot.Fields["cell_group_voltages"] = new("cell_group_voltages", "1695", "DA31", "", at, "car", "Value", "V", null,
            [.. Enumerable.Repeat(3.668m, 185), 3.668m - weakest / 1000]);
        shot.Fields["supply_v_dd02"] = new("supply_v_dd02", "1001", "DD02", "", at, "car", "Value", "V", volts);
        shot.Fields["soh_obd"] = new("soh_obd", "1695", "F4B2", "", at, "car", "Value", "%", soh);
        return new(shot, new(null, null, [], [], []), "NCM", "19628", null, Guid.Empty, null, [], false,
            new(at, capacity, 2, 0.3m, 0.4m, 5, 143.4m, 149.3m));
    }

    private static FaultCheck Check(params (string Code, byte Status)[] codes)
    {
        var check = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        foreach (var (code, status) in codes)
            check.Codes.Add(new("0x1301", "ADCU", code, status, 0xFF, null, null,
                status == 0x2F ? ["active", "confirmed"] : status == 0x28 ? ["confirmed", "history"] : ["incomplete"]));
        return check;
    }

    [Fact]
    public void ChangesSincePreviousCheck()
    {
        var before = new CheckState(DateTime.UtcNow.AddDays(-30), "19628", Check(("C10001", 0x28), ("D00001", 0x50)), Energy(99, 8, 12.6m, 151));
        var now = new CheckState(DateTime.UtcNow, "19000", Check(("C10001", 0x28), ("C20002", 0x2F)), Energy(95, 16, 12.2m, 145));
        var alerts = Watch.Compare(now, before).ToDictionary(a => a.Key);
        Assert.Equal(Grade.Poor, alerts["odometerBack"].Level);
        Assert.Equal(Grade.Poor, alerts["newFaults"].Level);
        Assert.Single(alerts["newFaults"].Items!);
        // SOH by measured capacity (151 → 145 Ah of 143.4–149.3) takes precedence over OBD.
        Assert.Equal((103.2m, 99.1m, Grade.Attention), (alerts["sohDrop"].Before!.Value, alerts["sohDrop"].After!.Value, alerts["sohDrop"].Level));
        Assert.Equal(Grade.Attention, alerts["capacityDrop"].Level);
        Assert.Equal(186, alerts["weakCell"].Cell);
        Assert.Equal(Grade.Attention, alerts["supplyDrop"].Level);
        Assert.Empty(Watch.Compare(before, before));
        // A 12 V reading while DC-DC charges is not compared.
        Assert.DoesNotContain(Watch.Compare(now with { Energy = Energy(95, 16, 14.2m, 145) }, before), a => a.Key.StartsWith("supply", StringComparison.Ordinal));
    }

    [Fact]
    public void ChargingSummary()
    {
        var t = DateTime.UtcNow;
        ChargePoint P(int s, decimal soc, decimal amps) => new(t.AddSeconds(s), soc, amps, 700, null, null, null, 11, null, null, 0);
        var sum = ChargeSummary.From([P(0, 40, -10), P(600, 41, -10), P(1200, 42, -12)])!;
        Assert.Equal(TimeSpan.FromMinutes(20), sum.Duration);
        Assert.Equal(8.4m, sum.PeakKw);
        Assert.Equal(2.45m, sum.EnergyKwh);
        Assert.Equal(0.1m, sum.SocPerMinute);
        Assert.Equal(11m, sum.LimitKw);
        Assert.Null(ChargeSummary.From([P(0, 40, -10)]));
    }

    [AvaloniaFact]
    public void SupplyCardShowsSources()
    {
        var root = Directory.CreateTempSubdirectory();
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true));
        var window = new Shell(vm, null, false) { Width = 1280, Height = 720 };
        window.Show();
        vm.AcceptCommand.Execute(null);
        vm.Settings.Russian = true;
        vm.Battery = Energy(99, 8, 12.3m, 151).Snapshot;
        window.Navigate(7);
        window.UpdateLayout();
        var text = string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));
        Assert.True(text.Contains("12,3"), text);
        Assert.Contains("АКБ разряжена, проверьте её", text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PurchaseReportAndChangesAfterTwoChecks()
    {
        var root = Directory.CreateTempSubdirectory();
        var vm = new Workspace(new(root.FullName, Path.Combine(root.FullName, "sessions"), true), 39133);
        var window = new Shell(vm, null, false) { Width = 1280, Height = 720 };
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            vm.Settings.Russian = true;
            for (int round = 0; round < 2; round++)
            {
                await vm.ConnectCommand.ExecuteAsync(true);
                Assert.True(vm.Online);
                await vm.ScanCommand.ExecuteAsync(true);
                Assert.NotNull(vm.Check);
                if (round == 0) await vm.DisconnectCommand.ExecuteAsync(null);
            }
            Assert.NotNull(vm.Alerts);
            window.Navigate(1);
            window.UpdateLayout();
            var text = string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));
            Assert.Contains("Изменения с прошлой проверки", text);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content is TextBlock { Text: "Проверка перед покупкой" } ||
                b.Content?.ToString() == "Проверка перед покупкой");
            using var session = vm.Library.Open(vm.Session!.Id);
            var projection = new SessionProjection(session, vm.Data, true, Disclosure.Masked, MediaLogs.Exclude);
            var report = Report.Purchase(projection.Data, vm.Data, true, vm.Alerts);
            string html = report.Html();
            foreach (var part in new[] { "Проверка перед покупкой", "Итог", "Вывод", "VIN в блоках", "Неисправности простыми словами", "Ограничения" })
                Assert.Contains(part, html);
            Assert.DoesNotContain(vm.Link!.Vin, html);
            using var pdf = new MemoryStream();
            report.Pdf(pdf);
            Assert.True(pdf.Length > 2000);
        }
        finally
        {
            if (vm.Link != null) await vm.DisconnectCommand.ExecuteAsync(null);
            window.Close();
        }
    }
}
