namespace Z001Diag.Core;

/// <summary>One line of a battery conclusion: a localized label, the value as text, and how it looks.</summary>
public sealed record SummaryRow(string Label, string Value, Grade Level, string? Note = null);

/// <summary>Short conclusions for one battery: the verdict first, then the rows behind it.</summary>
public sealed record BatteryConclusion(string Battery, Grade Level, string Verdict, IReadOnlyList<SummaryRow> Rows);

/// <summary>Localization supplied by the caller (application or report): text by key, number with a format, unit.</summary>
public sealed record SummaryText(Func<string, string> T, Func<decimal?, string, string> N, Func<string, string> U);

// Stage 7, trip 3: the BMS of the 2024 car reports its own SOH (489A, equal to the weakest cell's SOH in 480E),
// the rated cell capacity (DA04) and the capacity of every cell (4982, min 496A and max 4969 with the cell number).
// These short conclusions are shown right after a check: on the overview, on the battery health page and in the
// pre-purchase report. Every number comes from the snapshot; nothing here sends a request.
public static class BatterySummary
{
    public static readonly string[] BatteryModules = ["0x1695", "0x1635"];
    private static readonly string[] SupplyCodes = ["U3003", "U3006", "U3007", "P0562", "C0564"];

    public static decimal? Soh(BatterySnapshot? shot, CapacityEstimate? measured = null) =>
        shot?.Number("bms_soh") is decimal bms and > 50 and <= 110 ? bms
            : measured?.Health ?? shot?.Number("soh_obd") ?? (shot == null ? null : BatteryHealth.Candidate(shot)?.Min);

    public static (decimal Low, decimal High)? RatedAh(BatterySnapshot? shot) =>
        shot?.Number("cell_rated_ah") is decimal rated and > 50 and < 400 ? (rated, rated) : null;

    /// <summary>What the BMS says the pack was built as (EE15 Ah, EE16 kWh, EE17 V), read on the 2024 car.</summary>
    public static string? Nameplate(BatterySnapshot? shot, SummaryText text)
    {
        if (shot == null) return null;
        var (n, u) = (text.N, text.U);
        var parts = new[]
        {
            shot.Number("pack_rated_ah") is decimal ah ? $"{n(ah, "0.0")} {u("Ah")}" : null,
            shot.Number("pack_rated_v") is decimal volts ? $"{n(volts, "0")} {u("V")}" : null,
            shot.Number("pack_rated_kwh") is decimal energy ? $"{n(energy, "0.0")} {u("kWh")}" : null
        }.OfType<string>().ToArray();
        return parts.Length == 0 ? null : string.Join("   ·   ", parts);
    }

    public static BatteryConclusion? HighVoltage(BatterySnapshot? shot, CapacityEstimate? measured, decimal? nominalKwh,
        IEnumerable<Fault>? faults, SummaryText text, IReadOnlyList<SelfTest>? tests = null)
    {
        if (shot == null) return null;
        var (t, n, u) = (text.T, text.N, text.U);
        List<SummaryRow> rows = [];
        decimal? bms = shot.Number("bms_soh") is decimal b and > 50 and <= 110 ? b : null;
        decimal? soh = Soh(shot, measured);
        string source = bms != null ? t("sumSourceBms") : measured?.Health != null ? t("sumSourceMeasured") :
            shot.Number("soh_obd") != null ? "OBD F4B2" : t("sumSourceCandidate");
        Grade Health(decimal? v) => v is not decimal x ? Grade.Unknown : x >= 90 ? Grade.Normal : x >= 80 ? Grade.Attention : Grade.Poor;
        if (soh != null) rows.Add(new(t("sumSoh"), $"{n(soh, "0.##")} %", Health(soh), source));
        decimal? rated = shot.Number("cell_rated_ah");
        if (rated != null) rows.Add(new(t("sumRated"), $"{n(rated, "0.00")} {u("Ah")}", Grade.Unknown, "BMS DA04"));
        if (Nameplate(shot, text) is { } plate) rows.Add(new(t("sumNameplate"), plate, Grade.Unknown, "BMS EE15–EE17"));
        decimal? weakAh = shot.Number("cell_capacity_min"), strongAh = shot.Number("cell_capacity_max");
        decimal? capacityAh = weakAh ?? measured?.Ah;
        decimal? energy = soh != null && nominalKwh > 0 ? Math.Round(nominalKwh.Value * soh.Value / 100, 1) : null;
        if (capacityAh != null || energy != null)
            rows.Add(new(t("sumCapacity"), string.Join("   ·   ", new[]
                {
                    capacityAh == null ? null : $"{n(capacityAh, "0.##")} {u("Ah")}",
                    energy == null ? null : $"≈ {n(energy, "0.#")} {u("kWh")}"
                }.Where(s => s != null)), Health(soh), weakAh != null ? t("sumByWeakest") : measured != null ? t("sumSourceMeasured") : null));
        var cellSoh = shot.Fields.GetValueOrDefault("cell_soh")?.Array;
        string? CellSoh(int? cell) => cell is int i && cellSoh is { } all && i >= 1 && i <= all.Length && all[i - 1] > 0
            ? $"   ·   SOH {n(all[i - 1], "0.##")} %" : null;
        if (weakAh != null)
        {
            int? cell = (int?)shot.Number("cell_capacity_min_index");
            rows.Add(new(t("sumWeakest"), $"#{cell}   ·   {n(weakAh, "0.00")} {u("Ah")}{CellSoh(cell)}", Health(soh)));
        }
        if (strongAh != null)
        {
            int? cell = (int?)shot.Number("cell_capacity_max_index");
            rows.Add(new(t("sumStrongest"), $"#{cell}   ·   {n(strongAh, "0.00")} {u("Ah")}{CellSoh(cell)}", Grade.Unknown));
        }
        var capacities = shot.Fields.GetValueOrDefault("cell_capacities")?.Array?.Where(v => v > 0).ToArray();
        if (capacities is { Length: > 1 } && rated is decimal r && r > 0)
        {
            decimal spread = Math.Round((capacities.Max() - capacities.Min()) / r * 100, 2);
            rows.Add(new(t("sumCapacitySpread"), $"{n(spread, "0.##")} %   ·   {capacities.Length}",
                spread <= 3 ? Grade.Normal : spread <= 6 ? Grade.Attention : Grade.Poor));
        }
        var balance = BatteryHealth.Balance(shot);
        if (balance.SpreadMv is decimal mv)
            rows.Add(new(t("sumVoltageSpread"), $"{n(mv, "0")} {u("mV")}   ·   ↓ #{balance.LowVoltageCell}   ↑ #{balance.HighVoltageCell}",
                mv <= 20 ? Grade.Normal : mv <= 40 ? Grade.Attention : Grade.Poor));
        if (balance.SocSpread is decimal socSpread)
            rows.Add(new(t("sumSocSpread"), $"{n(socSpread, "0.##")} %   ·   ↓ #{balance.LowSocCell}   ↑ #{balance.HighSocCell}",
                socSpread <= 3 ? Grade.Normal : socSpread <= 6 ? Grade.Attention : Grade.Poor));
        if (shot.Number("hv_soc") is decimal soc)
            rows.Add(new(t("sumSoc"), $"{n(soc, "0.#")} %" + (shot.Number("pack_voltage") is decimal pv ? $"   ·   {n(pv, "0.#")} {u("V")}" : ""), Grade.Unknown));
        if (faults != null)
        {
            var own = faults.Where(f => BatteryModules.Contains(f.Address) && f.IsFault).ToList();
            int active = own.Count(f => f.Categories.Contains("active"));
            rows.Add(new(t("sumFaults"), active > 0 ? $"{t("active")} {active}: {string.Join(", ", own.Select(f => f.Sae))}" :
                own.Count > 0 ? $"{t("sumStored")} {own.Count}: {string.Join(", ", own.Select(f => f.Sae))}" : t("sumNoFaults"),
                active > 0 ? Grade.Poor : own.Count > 0 ? Grade.Attention : Grade.Normal));
        }
        rows.AddRange(SelfTests.Rows(tests, text));
        var graded = rows.Where(x => x.Level != Grade.Unknown).Select(x => x.Level).ToArray();
        var level = graded.Length == 0 ? Grade.Unknown : graded.Max();
        string verdict = soh switch
        {
            null => t("sumVerdictNoSoh"),
            >= 98 => string.Format(t("sumVerdictNew"), n(Math.Max(0, 100 - soh.Value), "0.#")),
            >= 95 => string.Format(t("sumVerdictGreat"), n(100 - soh.Value, "0.#")),
            >= 90 => string.Format(t("sumVerdictGood"), n(100 - soh.Value, "0.#")),
            >= 80 => string.Format(t("sumVerdictWorn"), n(100 - soh.Value, "0.#")),
            _ => string.Format(t("sumVerdictBad"), n(100 - soh.Value, "0.#"))
        };
        if (level > Health(soh) && soh != null) verdict += " " + t("sumVerdictCheck");
        return new("hv", level, verdict, rows);
    }

    public static BatteryConclusion? LowVoltage(BatterySnapshot? shot, IEnumerable<Fault>? faults, SummaryText text)
    {
        (string Key, decimal? Value)[] sources = [("supply_v_dd02", shot?.Number("supply_v_dd02")), ("cem_voltage", shot?.Number("cem_voltage")),
            ("lv_sensor", shot?.Number("lv_sensor")), ("low_volt_rail", shot?.Number("low_volt_rail"))];
        var known = sources.Where(s => s.Value is > 5 and < 20).ToArray();
        if (known.Length == 0) return null;
        var (t, n, u) = (text.T, text.N, text.U);
        decimal high = known.Max(s => s.Value!.Value);
        bool charging = high >= Watch.RestVolts;
        var rest = charging ? Grade.Unknown : high >= 12.6m ? Grade.Normal : high >= 12.4m ? Grade.Attention : Grade.Poor;
        List<SummaryRow> rows =
        [
            new(t("sumLvVolts"), string.Join("   ·   ", known.Select(s => $"{n(s.Value, "0.00")} {u("V")} {t("supply_" + s.Key)}")), rest),
            new(t("sumLvState"), charging ? t("sumLvCharging") : t("supplyRest_" + rest), rest)
        ];
        if (faults != null)
        {
            var low = faults.Where(f => f.IsFault && SupplyCodes.Contains(f.Sae[..5])).ToList();
            int active = low.Count(f => f.Categories.Contains("active"));
            rows.Add(new(t("sumLvFaults"), low.Count == 0 ? t("sumNoFaults") :
                $"{(active > 0 ? t("active") + " " + active : t("sumStored") + " " + low.Count)}: {string.Join(", ", low.Select(f => f.Module + " " + f.Sae).Distinct())}",
                active > 0 ? Grade.Poor : low.Count > 0 ? Grade.Attention : Grade.Normal));
        }
        rows.Add(new(t("sumLvUnknown"), t("sumLvUnknownText"), Grade.Unknown));
        var graded = rows.Where(x => x.Level != Grade.Unknown).Select(x => x.Level).ToArray();
        var level = graded.Length == 0 ? Grade.Unknown : graded.Max();
        string verdict = charging ? t("sumLvVerdictCharging") : t("sumLvVerdict_" + rest);
        return new("lv", level, verdict, rows);
    }
}
