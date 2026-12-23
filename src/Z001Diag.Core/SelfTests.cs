namespace Z001Diag.Core;

/// <summary>What a module says about one of its own checks: a fault now, a stored fault, failed earlier, not finished yet, or no fault.</summary>
public enum SelfTestState { Passed, Pending, History, Stored, Active }

public sealed record SelfTestCheck(string Address, string Module, string Code, SelfTestState State)
{
    public string Sae => DtcBook.Sae(Code);
}

public sealed record SelfTest(string Id, IReadOnlyList<SelfTestCheck> Checks)
{
    public int Count(SelfTestState state) => Checks.Count(c => c.State == state);
    public IEnumerable<SelfTestCheck> Problems => Checks.Where(c => c.State >= SelfTestState.History).OrderByDescending(c => c.State);
    public Grade Level => Count(SelfTestState.Active) > 0 ? Grade.Poor : Problems.Any() ? Grade.Attention :
        Count(SelfTestState.Passed) > 0 ? Grade.Normal : Grade.Unknown;
}

// rc.11, BAT-12: the battery module watches insulation, contactors, precharge, fuses, balancing, temperatures and sensors
// itself and keeps a diagnostic code for every check. 0x19 0x0A lists the codes it supports, 0x19 0x02 FF those with a
// status: a supported code without a status has no recorded fault. Nothing here sends a request or starts a test.
public static class SelfTests
{
    /// <summary>The groups the modules of this check know, or null while no battery module has been read.</summary>
    public static IReadOnlyList<SelfTest>? Evaluate(Catalog data, FaultCheck? check)
    {
        if (check == null) return null;
        var read = check.Modules.Where(m => m.Available != null && m.Supported is { Length: > 0 })
            .GroupBy(m => m.Address).ToDictionary(g => g.Key, g => g.Last());
        if (!BatterySummary.BatteryModules.Any(read.ContainsKey)) return null;
        var found = check.Codes.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.Last());
        List<SelfTest> tests = [];
        foreach (var row in data.Rows("selftests"))
        {
            var order = row["codes"]!.AsArray().Select((c, i) => (Code: c!.ToString(), i)).ToDictionary(x => x.Code, x => x.i);
            var checks = row["modules"]!.AsArray().Select(m => "0x" + m).Where(read.ContainsKey)
                .SelectMany(address => read[address].Supported!.Distinct()
                    .Where(code => order.ContainsKey(DtcBook.Sae(code)[..5]))
                    .OrderBy(code => order[DtcBook.Sae(code)[..5]]).ThenBy(code => code, StringComparer.Ordinal)
                    .Select(code => new SelfTestCheck(address, read[address].Module, code, State(found.GetValueOrDefault(address + "/" + code)))))
                .ToArray();
            if (checks.Length > 0) tests.Add(new(row["id"]!.ToString(), checks));
        }
        return tests;
    }

    private static SelfTestState State(Fault? fault) => fault switch
    {
        null => SelfTestState.Passed,
        { IsFault: true } => fault.Categories.Contains("active") ? SelfTestState.Active : SelfTestState.Stored,
        { IsHistory: true } => SelfTestState.History,
        // Bit 4: not finished since the memory was cleared. Bit 6 alone: finished before, not repeated in this cycle.
        _ => (fault.Status & fault.Available & 0x10) != 0 ? SelfTestState.Pending : SelfTestState.Passed
    };

    /// <summary>The table names the codes of the battery module as BECM; the 2024 car calls the same module BMU.</summary>
    public static Description Describe(DtcBook book, SelfTestCheck check, bool russian, string? profile) =>
        book.Describe(check.Code, russian, BatterySummary.BatteryModules.Contains(check.Address) ? "BECM" : check.Module, profile);

    public static string Text(SelfTest test, SummaryText text)
    {
        var t = text.T;
        List<string> parts = [];
        foreach (var state in new[] { SelfTestState.Active, SelfTestState.Stored, SelfTestState.History })
            if (test.Checks.Where(c => c.State == state).ToArray() is { Length: > 0 } list)
                parts.Add($"{t("selfTest" + state)}: {string.Join(", ", list.Select(c => c.Module + " " + c.Sae))}");
        if (parts.Count == 0) parts.Add(t(test.Level == Grade.Normal ? "selfTestClean" : "selfTestNoResult"));
        parts.Add($"{t("selfTestCount")} {test.Checks.Count}");
        if (test.Count(SelfTestState.Pending) is > 0 and var waiting) parts.Add($"{t("selfTestPending")} {waiting}");
        return string.Join("   ·   ", parts);
    }

    /// <summary>Two lines for the short conclusions: insulation, then the other groups together.</summary>
    public static IEnumerable<SummaryRow> Rows(IReadOnlyList<SelfTest>? tests, SummaryText text)
    {
        if (tests == null) yield break;
        if (tests.FirstOrDefault(x => x.Id == "isolation") is { } isolation)
            yield return new(text.T("selftest_isolation"), Text(isolation, text), isolation.Level);
        var rest = tests.Where(x => x.Id != "isolation").ToArray();
        if (rest.Length == 0) yield break;
        var all = new SelfTest("all", rest.SelectMany(x => x.Checks).ToArray());
        yield return new(text.T("selfTestTitle"), Text(all, text), all.Level);
    }
}
