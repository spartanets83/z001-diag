using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;

namespace Z001Diag.App;

// Stage 7: battery health page — capacity measured from cell SOC and Ah counters, SOH candidates, load, cell balance.
public sealed partial class Workspace
{
    internal List<CapacityPoint> CapacityPoints = [];
    internal CapacityEstimate? Capacity;
    internal static readonly TimeSpan CapacityPeriod = TimeSpan.FromSeconds(10), CapacityLimit = TimeSpan.FromMinutes(20);

    // Trip 3: the BMS reports the rated cell capacity (DA04, 148.50 Ah); the range from kWh and groups is the fallback.
    internal (decimal Low, decimal High)? NominalAh() => BatterySummary.RatedAh(Battery) ??
        BatteryHealth.Nominal((decimal?)Passport?.Capacity ?? (decimal?)Data.Rows("packs").FirstOrDefault(p => p["id"]?.ToString() == "zeekr001-2024-qilin-100")?["nominal_kwh"],
            Battery?.Cells?.Length ?? Passport?.Groups);

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task MeasureCapacityAsync(CancellationToken token)
    {
        if (Working || Link is not { } link) return;
        Working = true;
        Operation = "measureCapacity";
        Warning = "";
        CapacityPoints = [];
        Changed?.Invoke();
        try
        {
            await link.Refresh(token);
            await link.EnsureStationary(token);
            var reader = new BatteryReader(Data, link);
            Battery ??= await reader.Capture(token, Demo);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            int silent = 0;
            while (timer.Elapsed < CapacityLimit)
            {
                await link.Refresh(token);
                await link.EnsureStationary(token);
                var shot = await reader.Capture(token, Demo, only: BatteryHealth.Channels);
                if (BatteryHealth.Point(shot) is { } point)
                {
                    silent = 0;
                    CapacityPoints.Add(point);
                    Capacity = BatteryHealth.Estimate(CapacityPoints, NominalAh()) ?? Capacity;
                }
                else if (++silent >= LivePoll.SilentLimit) throw new InvalidOperationException(LivePoll.NoAnswer);
                Changed?.Invoke();
                await Task.Delay(CapacityPeriod, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Error(ex); }
        finally
        {
            if (BatteryHealth.Estimate(CapacityPoints, NominalAh()) is { } result) Capacity = result;
            if (Battery != null && Capacity != null) { EvaluateBattery(); RefreshAlerts(); }
            Finish();
        }
    }
}

public sealed partial class Shell
{
    private Control HealthView()
    {
        var main = Column();
        var actions = Row();
        if (vm.Online && !vm.Working)
        {
            actions.Children.Add(Command("readBattery", vm.BatteryCommand, primary: vm.Battery == null));
            actions.Children.Add(Command("measureCapacity", vm.MeasureCapacityCommand, primary: vm.Battery != null));
        }
        if (vm.Operation == "measureCapacity") actions.Children.Add(Command("cancel", vm.MeasureCapacityCancelCommand));
        main.Children.Add(actions);
        main.Children.Add(Label(T("capacityHint"), 13, Sub));
        if (vm.Battery is not { } shot)
        {
            main.Children.Add(Label(T("batteryEmpty"), 16, Sub));
            SelfTestCards(main);
            main.Children.Add(StateBox());
            return main;
        }
        if (ConclusionsBox() is { } conclusions) main.Children.Add(conclusions);
        var nominal = vm.NominalAh();
        var capacity = vm.Capacity;
        var candidate = BatteryHealth.Candidate(shot);
        var balance = BatteryHealth.Balance(shot);
        decimal? spread = balance.SpreadMv;
        decimal? health = BatterySummary.Soh(shot, capacity) ?? vm.Charge?.Health;
        Grade Level(decimal? value, decimal good, decimal fair, bool lower) => value is not decimal v ? Grade.Unknown :
            lower ? v <= good ? Grade.Normal : v <= fair ? Grade.Attention : Grade.Poor
                  : v >= good ? Grade.Normal : v >= fair ? Grade.Attention : Grade.Poor;
        var grades = new[] { Level(health, 90, 80, false), Level(spread, 20, 40, true) }.Where(g => g != Grade.Unknown).ToArray();
        var overall = grades.Length == 0 ? Grade.Unknown : grades.Max();
        main.Children.Add(Row(Label(T(overall.ToString()), 23, Tone(overall), true),
            Label(T("preliminary") + " · " + shot.At.ToLocalTime().ToString("g", Locale), 14, Sub)));

        var soh = Column(Label(T("capacityTitle"), 18, Ink, true));
        if (shot.Number("bms_soh") is decimal bms)
            soh.Children.Add(Label($"{T("sohBms")}   {F(bms, "0.##")} %   ·   489A   ·   {T("sohBmsNote")}", 19, Tone(Level(bms, 90, 80, false)), true));
        if (shot.Fields.GetValueOrDefault("cell_capacities")?.Array?.Where(v => v > 0).ToArray() is { Length: > 0 } ah)
            soh.Children.Add(Label($"{T("cellCapacities")}   {F(ah.Min(), "0.00")}–{F(ah.Max(), "0.00")} {Unit("Ah")}   ·   μ {F(Math.Round(ah.Average(), 2), "0.00")}   ·   " +
                $"↓ #{F(shot.Number("cell_capacity_min_index"), "0")}   ↑ #{F(shot.Number("cell_capacity_max_index"), "0")}   ·   {ah.Length}   ·   4982", 15, Ink));
        if (capacity != null)
        {
            soh.Children.Add(Label($"{T("sohCapacity")}   {F(capacity.Health)} %   [{F(capacity.HealthLow)}–{F(capacity.HealthHigh)}]",
                19, Tone(Level(capacity.Health, 90, 80, false)), true));
            soh.Children.Add(Label($"{T("capacityBms")}   {F(capacity.Ah)} ± {F(capacity.Error)} {Unit("Ah")}   ·   ΔSOC {F(capacity.DeltaSoc)} %   ·   {F(capacity.DeltaAh)} {Unit("Ah")}   ·   {capacity.Points}   ·   {capacity.At.ToLocalTime().ToString("g", Locale)}", 14, Ink));
        }
        else soh.Children.Add(Label(T("capacityNone"), 15, Sub));
        if (vm.Operation == "measureCapacity")
        {
            var points = vm.CapacityPoints;
            decimal delta = points.Count < 2 ? 0 : points.Max(p => p.Soc) - points.Min(p => p.Soc);
            soh.Children.Add(Label($"{T("capacityProgress")}   {points.Count}   ·   ΔSOC {F(delta, "0.###")} %   ·   {T(delta < BatteryHealth.MinimumDeltaSoc ? "capacityWait" : "capacityReady")}", 14, Accent, true));
        }
        if (shot.Number("cell_rated_ah") is decimal rated)
            soh.Children.Add(Label($"{T("capacityRated")}   {F(rated, "0.00")} {Unit("Ah")}   ·   DA04", 14, Ink));
        else if (nominal is { } n)
            soh.Children.Add(Label($"{T("capacityNominal")}   {F(n.Low)}–{F(n.High)} {Unit("Ah")}   ·   {T("nominalNote")}", 13, Sub));
        if (vm.Charge?.Health is decimal charged)
            soh.Children.Add(Label($"{T("sohCharge")}   {F(charged)} %   [{F(vm.Charge.Lower)}–{F(vm.Charge.Upper)}]", 15, Ink));
        if (shot.Number("soh_obd") is decimal obd)
            soh.Children.Add(Label($"{T("sohObd")}   {F(obd)} %", 15, Ink));
        if (candidate != null)
            soh.Children.Add(Label($"{T("sohCandidate")}   {F(candidate.Min)} %   ·   {F(candidate.Mean)} / {F(candidate.Max)} %   ·   {candidate.Cells}   ·   {candidate.Did}", 15, Ink));
        main.Children.Add(Box(soh));
        if (NameplateBox(shot) is { } nameplate) main.Children.Add(nameplate);
        SelfTestCards(main);

        var throughput = BatteryHealth.Load(shot, capacity?.Ah ?? vm.Charge?.CounterAh ?? (nominal is { } m ? (m.Low + m.High) / 2 : null),
            shot.Number("pack_voltage"));
        if (throughput != null)
            main.Children.Add(Box(Column(Label(T("loadTitle"), 18, Ink, true),
                Label($"{T("dischargedAh")}   {F(throughput.DischargeAh, "0")} {Unit("Ah")}   ·   {T("chargedAh")}   {F(throughput.ChargeAh, "0")} {Unit("Ah")}   ·   ≈ {F(throughput.EnergyKwh, "0")} {Unit("kWh")}", 15, Ink),
                Label($"{T("equivalentCycles")}   {F(throughput.Cycles, "0")}   ·   {vm.Passport?.Odometer ?? "—"} {Unit("km")}", 15, Ink))));

        var cells = Column(Label(T("balanceTitle"), 18, Ink, true));
        if (spread != null)
            cells.Children.Add(Label($"{T("voltageSpread")}   {F(spread, "0")} {Unit("mV")}   ·   ↓ #{balance.LowVoltageCell}   ↑ #{balance.HighVoltageCell}   ·   {T(Level(spread, 20, 40, true).ToString())}", 15, Tone(Level(spread, 20, 40, true)), true));
        if (balance.SocSpread != null)
            cells.Children.Add(Label($"{T("socSpread")}   {F(balance.SocSpread, "0.##")} %   ·   ↓ #{balance.LowSocCell}   ↑ #{balance.HighSocCell}", 15, Ink));
        if (shot.Number("cell_min_v") is decimal low && shot.Number("cell_max_v") is decimal high)
            cells.Children.Add(Label($"{T("cellExtremes")}   {F(low)} – {F(high)} {Unit("V")}   ·   μ {F(shot.Number("cell_v_mean"))} {Unit("V")}", 14, Sub));
        if (cells.Children.Count == 1) cells.Children.Add(Label(T("batteryEmpty"), 14, Sub));
        main.Children.Add(Box(cells));
        if (vm.Trend.Count > 0) main.Children.Add(WearPanel());
        main.Children.Add(StateBox());
        return main;
    }
}
