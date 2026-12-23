using System.Globalization;
using Z001Diag.Core;

namespace Z001Diag.Reports;

// One-page "check before purchase": verdict first, then VIN and odometer consistency, battery, faults in plain words,
// restraints (SRS), software and what changed since the previous check. Built from the same projected session data,
// so the privacy level of the report applies.
public sealed partial class Report
{
    private Report(bool russian, string subtitle, string titleKey)
    {
        this.russian = russian;
        culture = CultureInfo.GetCultureInfo(russian ? "ru-RU" : "en-US");
        this.subtitle = subtitle;
        this.titleKey = titleKey;
    }

    private string ClearText(ClearResult clear) => T("clear_" + clear.State) +
        (clear.Nrc is byte nrc ? $"   NRC {nrc:X2}" : clear.Nack is byte nack ? $"   NACK {nack:X2}" : "") +
        (clear.Before.Length > 0 ? $"   ·   {T("clearedBefore")} {string.Join(" ", clear.Before.Select(DtcBook.Sae))}" : "") +
        (clear.After is { Length: > 0 } left ? $"   ·   {T("clearedAfter")} {string.Join(" ", left.Select(DtcBook.Sae))}" : "");

    public static Report Purchase(SessionData data, Catalog catalog, bool russian, IReadOnlyList<Alert>? alerts = null)
    {
        var culture = CultureInfo.GetCultureInfo(russian ? "ru-RU" : "en-US");
        var probe = new Report(russian, "", "purchaseTitle");
        string T(string key) => probe.T(key);
        string Date(DateTime at) => data.Level == Disclosure.Anonymous ? (at - DateTime.UnixEpoch).ToString("c", culture) : at.ToLocalTime().ToString("g", culture);
        var h = data.Header;
        var report = new Report(russian, string.Join("   /   ", new[] { T(data.Level.ToString()), Date(h.Started) }), "purchaseTitle");
        string N(decimal? value, string format = "0.##") => value?.ToString(format, culture) ?? "—";
        string U(string unit) => report.Unit(unit);
        void Start(string key) => report.sections.Add(new(T(key), []));
        void Add(string label, string? content, bool warning = false) =>
            report.sections[^1].Lines.Add(new(label, string.IsNullOrWhiteSpace(content) ? T("none") : content, warning));
        var p = data.Passport;
        var check = data.Checks.FirstOrDefault();
        var faults = check?.Codes.Where(c => c.IsFault).ToList() ?? [];
        var active = faults.Count(c => c.Categories.Contains("active"));
        var integrity = data.Integrity;
        var srs = integrity.Srs.Codes.Where(c => c.Fault.IsFault).ToList();
        var energy = data.Battery;
        var shot = energy?.Snapshot;
        decimal? health = Watch.Health(energy);
        var capacity = energy?.Capacity;
        var candidate = shot == null ? null : BatteryHealth.Candidate(shot);
        var balance = shot == null ? null : BatteryHealth.Balance(shot);
        decimal? supply = Watch.Supply(shot);
        string vinDid = catalog.Get("identity", "sea")["vin"]!.ToString();
        var vins = data.Fields.Where(f => f.Did == vinDid && f.Raw.Length == 34).GroupBy(f => f.Address).Select(g => g.Last()).ToList();
        int vinSame = vins.Count(f => f.Value == h.Vin), vinBlank = vins.Count(f => !PartNumbers.Written(f.Raw));
        var vinOther = vins.Where(f => f.Value != h.Vin && PartNumbers.Written(f.Raw)).Select(f => f.Address).ToList();
        var distances = integrity.Sources.Where(s => s.Code == null).ToList();

        // Verdict: the few facts a buyer needs first.
        Start("purchaseVerdict");
        List<string> concerns = [];
        if (vinOther.Count > 0) concerns.Add(T("concernVin"));
        if (integrity.Gaps.Any(g => g.Left.Code == null && g.Right.Code == null)) concerns.Add(T("concernOdometer"));
        if (alerts?.Any(a => a.Key == "odometerBack") == true) concerns.Add(T("concernOdometerBack"));
        if (srs.Any(c => c.Fault.Categories.Contains("active"))) concerns.Add(T("concernSrs"));
        if (health is < 85) concerns.Add(T("concernBattery"));
        if (balance?.SpreadMv is > 40) concerns.Add(T("concernCells"));
        if (active > 0) concerns.Add(T("concernActive"));
        var cleared = data.Checks.SelectMany(c => c.Clears ?? []).Where(c => c.Sent).ToList();
        if (cleared.Count > 0) concerns.Add(T("concernCleared"));
        Add(T("recommendation"), concerns.Count == 0 ? T("verdictClean") : string.Join("; ", concerns), concerns.Count > 0);
        if (h.Vin.Length > 0) Add("VIN", h.Vin);
        Add(T("model"), $"{p?.Model}   {p?.Year}   {p?.Drive}   ·   {p?.Chemistry} {p?.Capacity} {U("kWh")}");
        Add(T("vinCheck"), $"{T("vinSame")} {vinSame}   ·   {T("vinBlank")} {vinBlank}" + (vinOther.Count > 0 ? $"   ·   {T("vinOther")} {string.Join(", ", vinOther)}" : ""), vinOther.Count > 0);
        if (distances.Count > 0)
        {
            decimal low = distances.Min(s => s.Km), high = distances.Max(s => s.Km);
            Add(T("distance"), $"{N(p?.Odometer is { } o && decimal.TryParse(o, out var km) ? km : high, "0")} {U("km")}   ·   {T("odometerSources")} {distances.Count}   ·   {N(low, "0")}–{N(high, "0")} {U("km")}",
                integrity.Gaps.Count > 0);
        }
        Add(T("batteryState"), health == null ? T("batteryUnknown") :
            $"SOH ≈ {N(health, "0.#")} %   ·   {(shot?.Number("bms_soh") != null ? T("sumSourceBms") : capacity != null ? T("sohByCapacity") : candidate != null ? T("sohByBms") : "SOH")}", health is < 85);
        Add(T("faultsState"), $"{T("active")} {active}   ·   {T("faults")} {faults.Count}   ·   {T("historyOnly")} {check?.HistoryOnly ?? 0}", active > 0);
        Add("SRS", srs.Count == 0 ? T("srsClean") : $"{T("faults")} {srs.Count}: {string.Join(", ", srs.Select(c => c.Fault.Sae))}", srs.Count > 0);

        // Trip 3: short conclusions for both batteries, the same rows as on the overview.
        var text = new SummaryText(T, (value, format) => N(value, format), U);
        var conclusions = new[] { BatterySummary.HighVoltage(shot, capacity, (decimal?)p?.Capacity, check?.Codes, text, SelfTests.Evaluate(catalog, check)),
            BatterySummary.LowVoltage(shot, check?.Codes, text) }.OfType<BatteryConclusion>().ToList();
        if (conclusions.Count > 0)
        {
            Start("sumTitle");
            foreach (var item in conclusions)
            {
                Add(T("sumBattery_" + item.Battery), item.Verdict, item.Level is Grade.Attention or Grade.Poor);
                foreach (var row in item.Rows)
                    Add(row.Label, row.Note == null ? row.Value : row.Value + "   ·   " + row.Note, row.Level is Grade.Attention or Grade.Poor);
            }
        }

        // Battery details.
        Start("purchaseBattery");
        if (shot == null) Add(T("status"), T("batteryUnknown"), true);
        else
        {
            if (capacity != null)
                Add(T("capacityBms"), $"{N(capacity.Ah, "0.#")} ± {N(capacity.Error, "0.#")} {U("Ah")}   ·   SOH {N(capacity.Health, "0.#")} % [{N(capacity.HealthLow, "0.#")}–{N(capacity.HealthHigh, "0.#")}]   ·   {T("nominalCalc")} {N(capacity.NominalLow, "0.#")}–{N(capacity.NominalHigh, "0.#")} {U("Ah")}");
            if (energy?.Charge?.Health is decimal charged) Add(T("sohCharge"), $"{N(charged, "0.#")} %");
            if (shot.Number("bms_soh") is decimal bms) Add(T("sohBms"), $"{N(bms)} %   ·   489A");
            if (shot.Number("cell_rated_ah") is decimal rated) Add(T("capacityRated"), $"{N(rated, "0.00")} {U("Ah")}   ·   DA04");
            if (candidate != null && shot.Number("bms_soh") == null) Add(T("sohCandidate"), $"{N(candidate.Min)} %   ·   {N(candidate.Mean)} / {N(candidate.Max)} %   ·   {candidate.Did}");
            var load = BatteryHealth.Load(shot, capacity?.Ah ?? energy?.Charge?.CounterAh, shot.Number("pack_voltage"));
            if (load != null) Add(T("throughput"), $"{N(load.DischargeAh, "0")} / {N(load.ChargeAh, "0")} {U("Ah")}   ·   {T("cycles")} {N(load.Cycles, "0")}");
            if (balance?.SpreadMv != null)
                Add(T("cellBalance"), $"{N(balance.SpreadMv, "0")} {U("mV")}   ·   ↓ #{balance.LowVoltageCell}   ↑ #{balance.HighVoltageCell}" +
                    (balance.SocSpread != null ? $"   ·   SOC {N(balance.SocSpread)} %" : ""), balance.SpreadMv > 40);
            Add(T("socNow"), $"{N(shot.Number("hv_soc"), "0.#")} %   ·   {N(shot.Number("pack_voltage"), "0.#")} {U("V")}");
        }
        if (supply != null) Add("12 " + U("V"), $"{N(supply)} {U("V")}" + (supply >= Watch.RestVolts ? "   ·   " + T("supplyCharging") : ""), supply is < 12.2m);

        // Faults in plain words, by system.
        Start("purchaseFaults");
        var book = new DtcBook(catalog);
        // rc.9: the diagnostic card in three levels.
        if (check != null)
        {
            var card = Triage.Card(catalog, check, russian);
            Add(T("triageTitle"), string.Join("   ·   ", new[] { Urgency.Stop, Urgency.Plan, Urgency.Watch }
                .Select(level => $"{T("urgency" + level)} {card.Count(t => t.Level == level)}")), card.Any(t => t.Level == Urgency.Stop));
            foreach (var item in card.Where(t => t.Level == Urgency.Stop))
                Add(T("urgencyStop"), $"{item.Fault.Module} {item.Fault.Sae} — {item.Meaning.Meaning}", true);
        }
        foreach (var module in faults.GroupBy(f => f.Address).OrderByDescending(g => g.Count(f => f.Categories.Contains("active"))))
        {
            var first = module.First();
            var row = catalog.Find("modules", first.Module);
            string domain = (string?)row?["domain"] ?? "unknown";
            int act = module.Count(f => f.Categories.Contains("active"));
            var kinds = module.Select(f => book.Describe(f.Code, russian, f.Module, check?.Profile).Failure).Where(x => x != null).GroupBy(x => x)
                .OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key);
            // Trip 3: codes with a checked meaning are spelled out; the rest stay a list of codes.
            var described = module.Select(f => (Fault: f, Text: book.Describe(f.Code, russian, f.Module, check?.Profile)))
                .Where(x => x.Text.Confidence == "verified").ToList();
            var plain = module.Where(f => described.All(x => x.Fault != f)).Select(f => f.Sae).ToList();
            Add(ModuleNames.Title(catalog, first.Module, first.Address, russian),
                $"{T("active")} {act}   ·   {T("faults")} {module.Count()}   ·   {string.Join("; ", kinds)}\n{T("hint_" + domain)}" +
                string.Concat(described.Select(x => $"\n{x.Fault.Sae} — {x.Text.Meaning}" + (x.Text.Note != null ? $" ({x.Text.Note})" : ""))) +
                (plain.Count > 0 ? $"\n{string.Join(", ", plain)}" : ""),
                act > 0);
        }
        if (faults.Count == 0) Add(T("faultsState"), T("noFaults"));
        if (check != null && check.NotTested > 0) Add(T("untested"), $"{check.NotTested}   ·   {T("untestedHint")}");

        if (alerts is { Count: > 0 })
        {
            Start("purchaseChanges");
            foreach (var alert in alerts.OrderByDescending(a => a.Level))
                Add(T("alert_" + alert.Key), alert.Items is { Length: > 0 } items ? string.Join(", ", items.Take(12)) :
                    alert.Cell is int cell ? $"#{cell}   {N(alert.Before, "0.#")} → {N(alert.After, "0.#")}" : $"{N(alert.Before)} → {N(alert.After)}",
                    alert.Level is Grade.Attention or Grade.Poor);
        }

        Start("purchaseSoftware");
        Add(T("blocks"), $"{data.Modules.Count(m => m.Responded)}   ·   {T("release")} {p?.Software ?? T("none")}");
        Add(T("softwareHint"), T("softwareFull"));

        Start("notes");
        Add("Z001 Diag", typeof(Report).Assembly.GetCustomAttributes(false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .Single().InformationalVersion.Split('+')[0]);
        Add(T("purchaseLimits"), T("purchaseLimitsText"));
        return report;
    }
}
