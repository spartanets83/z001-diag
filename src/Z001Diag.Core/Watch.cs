namespace Z001Diag.Core;

// What changed since the previous check of the same vehicle: new faults, battery wear, the weakest cell, 12 V, odometer.
public sealed record CheckState(DateTime At, string? Odometer, FaultCheck? Check, EnergyRecord? Energy);

public sealed record Alert(string Key, Grade Level, decimal? Before = null, decimal? After = null, string[]? Items = null, int? Cell = null);

public static class Watch
{
    public const decimal RestVolts = 13.2m;

    // Trip 3: the BMS SOH (489A) is confirmed on the 2024 car and comes first; the measured estimates follow.
    public static decimal? Health(EnergyRecord? e) => e == null ? null :
        (e.Snapshot.Number("bms_soh") is decimal bms and > 50 and <= 110 ? bms : (decimal?)null) ??
        e.Capacity?.Health ?? e.Charge?.Health ?? e.Snapshot.Number("soh_obd") ?? BatteryHealth.Candidate(e.Snapshot)?.Min;
    public static decimal? CapacityAh(EnergyRecord? e) => e?.Capacity?.Ah ?? e?.Charge?.CounterAh;
    public static decimal? Supply(BatterySnapshot? s) => s == null ? null :
        s.Number("supply_v_dd02") ?? s.Number("lv_sensor") ?? s.Number("cem_voltage") ?? s.Number("low_volt_rail");

    /// <summary>The lowest cell and how far it sits below the median, mV.</summary>
    public static (int Cell, decimal Mv)? Weakest(BatterySnapshot? s)
    {
        if (s?.Cells is not { Length: > 1 } cells) return null;
        decimal min = cells.Min();
        return (Array.IndexOf(cells, min) + 1, Math.Round((Assessment.Median(cells) - min) * 1000, 1));
    }

    public static List<Alert> Compare(CheckState now, CheckState before)
    {
        List<Alert> alerts = [];
        if (decimal.TryParse(now.Odometer, out var kmNow) && decimal.TryParse(before.Odometer, out var kmBefore) && kmNow < kmBefore)
            alerts.Add(new("odometerBack", Grade.Poor, kmBefore, kmNow));
        if (now.Check != null && before.Check != null)
        {
            var old = before.Check.Codes.Where(c => c.IsFault).Select(c => c.Key).ToHashSet();
            var current = now.Check.Codes.Where(c => c.IsFault).ToList();
            var added = current.Where(c => !old.Contains(c.Key)).ToList();
            if (added.Count > 0)
                alerts.Add(new("newFaults", added.Any(c => c.Categories.Contains("active")) ? Grade.Poor : Grade.Attention,
                    old.Count, current.Count, added.Select(c => c.Module + " " + c.Sae).ToArray()));
            var gone = before.Check.Codes.Where(c => c.IsFault && !current.Any(x => x.Key == c.Key)).ToList();
            if (gone.Count > 0) alerts.Add(new("goneFaults", Grade.Normal, old.Count, current.Count, gone.Select(c => c.Module + " " + c.Sae).ToArray()));
        }
        if (Health(before.Energy) is decimal h0 && Health(now.Energy) is decimal h1 && h0 - h1 >= 2)
            alerts.Add(new("sohDrop", h0 - h1 >= 5 ? Grade.Poor : Grade.Attention, h0, h1));
        if (CapacityAh(before.Energy) is decimal c0 && CapacityAh(now.Energy) is decimal c1 && c0 > 0 && (c0 - c1) / c0 >= 0.03m)
            alerts.Add(new("capacityDrop", Grade.Attention, c0, c1));
        var s0 = before.Energy?.Snapshot; var s1 = now.Energy?.Snapshot;
        if (s0?.Range?.Spread is decimal d0 && s1?.Range?.Spread is decimal d1 && (d1 - d0) * 1000 >= 10)
            alerts.Add(new("spreadGrowth", Grade.Attention, d0 * 1000, d1 * 1000));
        if (Weakest(s0) is { } w0 && Weakest(s1) is { } w1 && w0.Cell == w1.Cell && w1.Mv - w0.Mv >= 5)
            alerts.Add(new("weakCell", Grade.Attention, w0.Mv, w1.Mv, Cell: w1.Cell));
        if (Supply(s0) is decimal v0 && Supply(s1) is decimal v1 && v0 < RestVolts && v1 < RestVolts)
        {
            if (v1 < 12.2m) alerts.Add(new("supplyLow", Grade.Poor, v0, v1));
            else if (v0 - v1 >= 0.3m) alerts.Add(new("supplyDrop", Grade.Attention, v0, v1));
        }
        return alerts;
    }
}
