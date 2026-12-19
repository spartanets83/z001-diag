namespace Z001Diag.Core;

// Battery health from what the BMS reports (stage 7, 001 2024 BMU 0x1695).
// Capacity: the BMS integrates its cell SOC from current, so the slope of cell SOC against the Ah counters is the
// capacity the BMS works with. The 2024 BMU gives cell SOC to 1e-6 % and counters to 1 mAh, so ten minutes at a
// couple of amperes is enough for an estimate; charging gives a better one.
public sealed record CapacityPoint(DateTime At, decimal Soc, decimal NetAh, decimal? Current);

public sealed record CapacityEstimate(DateTime At, decimal Ah, decimal Error, decimal DeltaSoc, decimal DeltaAh, int Points,
    decimal? NominalLow, decimal? NominalHigh)
{
    public decimal? HealthLow => NominalHigh > 0 ? Math.Round((Ah - Error) / NominalHigh.Value * 100, 1) : null;
    public decimal? HealthHigh => NominalLow > 0 ? Math.Round((Ah + Error) / NominalLow.Value * 100, 1) : null;
    public decimal? Health => NominalLow > 0 && NominalHigh > 0 ? Math.Round(Ah * 2 / (NominalLow.Value + NominalHigh.Value) * 100, 1) : null;
}

public sealed record CellBalance(decimal? SpreadMv, int? LowVoltageCell, int? HighVoltageCell, decimal? SocSpread, int? LowSocCell, int? HighSocCell);

public sealed record HealthCandidate(decimal Min, decimal Mean, decimal Max, int Cells, string Did);

public sealed record Throughput(decimal DischargeAh, decimal ChargeAh, decimal? EnergyKwh, decimal? Cycles);

public static class BatteryHealth
{
    public const decimal MinimumDeltaSoc = 0.15m;
    public static readonly IReadOnlySet<string> Channels = new HashSet<string>
        { "cell_soc_avg", "cell_soc_min", "cell_soc_max", "discharge_counter", "charge_counter", "pack_current", "pack_voltage" };

    public static CapacityPoint? Point(BatterySnapshot shot) =>
        shot.Number("cell_soc_avg") is decimal soc && shot.Number("discharge_counter") is decimal discharged &&
        shot.Number("charge_counter") is decimal charged
            ? new(shot.At, soc, (discharged - charged) / 1000m, shot.Number("pack_current")) : null;

    /// <summary>Least squares of cell SOC against net discharged Ah: capacity = −100 / slope.</summary>
    public static CapacityEstimate? Estimate(IReadOnlyList<CapacityPoint> points, (decimal Low, decimal High)? nominal)
    {
        if (points.Count < 3) return null;
        double n = points.Count;
        double mx = points.Average(p => (double)p.NetAh), my = points.Average(p => (double)p.Soc);
        double sxx = points.Sum(p => Math.Pow((double)p.NetAh - mx, 2)), sxy = points.Sum(p => ((double)p.NetAh - mx) * ((double)p.Soc - my));
        decimal deltaSoc = points.Max(p => p.Soc) - points.Min(p => p.Soc);
        decimal deltaAh = points.Max(p => p.NetAh) - points.Min(p => p.NetAh);
        if (sxx <= 0 || deltaSoc < MinimumDeltaSoc || deltaAh <= 0) return null;
        double slope = sxy / sxx;
        if (slope >= 0) return null;
        double residual = points.Sum(p => Math.Pow((double)p.Soc - (my + slope * ((double)p.NetAh - mx)), 2));
        double se = n > 2 ? Math.Sqrt(residual / (n - 2) / sxx) : 0;
        // Resolution of the SOC value read (0.000001 %) and of the counters (1 mAh) bounds the error from below.
        double capacity = -100 / slope;
        double error = Math.Max(100 * se / (slope * slope), capacity * (0.002 / (double)deltaAh + 0.000002 / (double)deltaSoc));
        return new(points[^1].At, Math.Round((decimal)capacity, 1), Math.Round((decimal)error, 1), Math.Round(deltaSoc, 3),
            Math.Round(deltaAh, 3), points.Count, nominal?.Low, nominal?.High);
    }

    /// <summary>Nominal Ah of the pack from its kWh and series groups for a cell voltage range (no Ah in open sources).</summary>
    public static (decimal Low, decimal High)? Nominal(decimal? kwh, int? groups, decimal low = 3.60m, decimal high = 3.75m) =>
        kwh > 0 && groups > 0 ? (Math.Round(kwh.Value * 1000 / (groups.Value * high), 1), Math.Round(kwh.Value * 1000 / (groups.Value * low), 1)) : null;

    public static CellBalance Balance(BatterySnapshot shot) => new(
        shot.Range?.Spread * 1000, (int?)shot.Number("cell_min_index") ?? shot.Range?.Lowest,
        (int?)shot.Number("cell_max_index") ?? shot.Range?.Highest,
        shot.Number("cell_soc_max") - shot.Number("cell_soc_min"), (int?)shot.Number("cell_soc_min_index"), (int?)shot.Number("cell_soc_max_index"));

    /// <summary>Per-cell values the 2024 BMU keeps near 100 % (480E, 4837) — a state-of-health candidate, not confirmed.</summary>
    public static HealthCandidate? Candidate(BatterySnapshot shot)
    {
        foreach (var id in new[] { "cell_soh", "cell_soh_floor" })
            if (shot.Fields.GetValueOrDefault(id) is { Array: { Length: > 0 } values } field && values.All(v => v is > 50m and <= 110m))
                return new(values.Min(), Math.Round(values.Average(), 2), values.Max(), values.Length, field.Did);
        return null;
    }

    public static Throughput? Load(BatterySnapshot shot, decimal? capacityAh, decimal? packVoltage)
    {
        if (shot.Number("discharge_counter") is not decimal discharged || shot.Number("charge_counter") is not decimal charged) return null;
        decimal outAh = discharged / 1000, inAh = charged / 1000;
        return new(outAh, inAh, packVoltage > 0 ? Math.Round(outAh * packVoltage.Value / 1000, 0) : null,
            capacityAh > 0 ? Math.Round(outAh / capacityAh.Value, 1) : null);
    }
}

// Charging summary for the charge page (stage 7): duration, energy taken, power, SOC speed and the power limit.
public sealed record ChargeSummary(TimeSpan Duration, decimal? EnergyKwh, decimal? PeakKw, decimal? MeanKw, decimal? StartSoc,
    decimal? EndSoc, decimal? SocPerMinute, decimal? LimitKw)
{
    public static ChargeSummary? From(IReadOnlyList<ChargePoint> points)
    {
        if (points.Count < 2) return null;
        decimal energy = 0;
        bool any = false;
        for (int i = 1; i < points.Count; i++)
            if (points[i - 1].Power is decimal a && points[i].Power is decimal b)
            {
                energy += (a + b) / 2 * (decimal)(points[i].At - points[i - 1].At).TotalHours;
                any = true;
            }
        var powers = points.Where(p => p.Power != null).Select(p => p.Power!.Value).ToList();
        var duration = points[^1].At - points[0].At;
        decimal? start = points.FirstOrDefault(p => p.Soc != null)?.Soc, end = points.LastOrDefault(p => p.Soc != null)?.Soc;
        return new(duration, any ? Math.Round(energy, 2) : null, powers.Count > 0 ? Math.Round(powers.Max(), 1) : null,
            powers.Count > 0 ? Math.Round(powers.Average(), 1) : null, start, end,
            start != null && end != null && duration.TotalMinutes > 0 ? Math.Round((end.Value - start.Value) / (decimal)duration.TotalMinutes, 3) : null,
            points.LastOrDefault(p => p.Limit != null)?.Limit);
    }
}
