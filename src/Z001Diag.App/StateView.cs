using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

// rc.11: the battery module checks itself — insulation, contactors, sensors — and the same identifiers compared
// between the parked, READY and charging states. Reading only: no test is started and nothing is switched.
public sealed partial class Workspace
{
    internal List<StateShot> StateShots = [];
    internal (int Done, int Total) StateProgress;
    private Guid statesOf;

    /// <summary>The latest shot of every state, from this session and earlier sessions of the same car.</summary>
    internal void LoadStates(bool again = false)
    {
        if ((Session?.Id ?? Opened) is not { } id) { StateShots = []; statesOf = default; return; }
        if (!again && statesOf == id) return;
        statesOf = id;
        List<StateShot> shots = [];
        try
        {
            using var current = Library.Open(id);
            var header = current.Header();
            shots.AddRange(current.States<StateShot>());
            foreach (var summary in Library.List(e => Log.Write(Event.FileError, e)))
            {
                if (summary.Id == id || summary.Demo != header.Demo || summary.Profile != header.Profile ||
                    !FaultCheck.SameVehicle(header.Vin, summary.Vin)) continue;
                try
                {
                    using var db = Library.Open(summary.Id);
                    shots.AddRange(db.States<StateShot>());
                }
                catch (Exception ex) { Log.Write(Event.FileError, ex); }
            }
        }
        catch (Exception ex) { Log.Write(Event.FileError, ex); }
        StateShots = shots.Where(s => s.Values != null && StateReader.Labels.Contains(s.Label))
            .GroupBy(s => s.Label).Select(g => g.MaxBy(s => s.At)!).ToList();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CaptureStateAsync(string label, CancellationToken token)
    {
        if (Working || Link is not { } link || Session is not { } db) return;
        Working = true;
        Operation = "captureState";
        Warning = "";
        StateProgress = default;
        Changed?.Invoke();
        try
        {
            var shown = System.Diagnostics.Stopwatch.StartNew();
            var shot = await new StateReader(Data, link).Capture(label, token, (done, total) =>
            {
                StateProgress = (done, total);
                if (shown.ElapsedMilliseconds < 700) return;
                shown.Restart();
                Changed?.Invoke();
            });
            db.SaveState(shot);
            LoadStates(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Warning = "cancelled"; }
        catch (InvalidOperationException e) when (e.Message == StateReader.Unsupported) { Warning = StateReader.Unsupported; }
        catch (Exception ex) { Error(ex); }
        finally { Finish(); }
    }
}

public sealed partial class Shell
{
    private string? compareFile;

    private Avalonia.Media.IBrush SelfTone(SelfTestState state) => state switch
    {
        SelfTestState.Active => Tone(Grade.Poor),
        SelfTestState.Stored or SelfTestState.History => Tone(Grade.Attention),
        SelfTestState.Pending => Sub,
        _ => Ink
    };

    private string CheckName(DtcBook book, SelfTestCheck check)
    {
        var text = SelfTests.Describe(book, check, vm.Settings.Russian, vm.Check?.Profile);
        return string.IsNullOrWhiteSpace(text.Meaning) ? T("selfTestUnnamed") : text.Meaning;
    }

    private void SelfTestCards(StackPanel main)
    {
        var tests = SelfTests.Evaluate(vm.Data, vm.Check);
        if (tests == null)
        {
            main.Children.Add(Box(Column(Label(T("selfTestTitle"), 18, Ink, true), Label(T("selfTestNeedsCheck"), 14, Sub))));
            return;
        }
        var text = Summary;
        var book = new DtcBook(vm.Data);
        Control Line(SelfTestCheck c) => Label($"{c.Module}   {c.Sae}   ·   {T(c.State == SelfTestState.Pending ? "selfTestWaiting" : "selfTest" + c.State)}   ·   {CheckName(book, c)}", 13, SelfTone(c.State));
        string read = string.Format(T("selfTestAt"), vm.Check!.At.ToLocalTime().ToString("g", Locale));
        if (tests.FirstOrDefault(x => x.Id == "isolation") is { } isolation)
        {
            var card = Column(Label(T("selftest_isolation"), 18, Ink, true),
                Label(SelfTests.Text(isolation, text), 16, Tone(isolation.Level), true));
            foreach (var c in isolation.Checks.OrderByDescending(c => c.State)) card.Children.Add(Line(c));
            card.Children.Add(Label(T("isolationHint"), 12, Sub));
            card.Children.Add(Label(read, 12, Sub));
            main.Children.Add(Box(card));
        }
        var others = Column(Label(T("selfTestTitle"), 18, Ink, true));
        foreach (var test in tests.Where(x => x.Id != "isolation"))
        {
            others.Children.Add(Label($"{T("selftest_" + test.Id)}   —   {SelfTests.Text(test, text)}", 15, test.Level == Grade.Normal ? Ink : Tone(test.Level), test.Level > Grade.Normal));
            foreach (var c in test.Problems) others.Children.Add(Line(c));
        }
        others.Children.Add(Label(T("selfTestHint"), 12, Sub));
        others.Children.Add(Label(read, 12, Sub));
        main.Children.Add(Box(others));
    }

    private Control? NameplateBox(BatterySnapshot shot)
    {
        if (shot.Number("pack_rated_ah") is not decimal ah || shot.Number("pack_rated_v") is not decimal volts) return null;
        var box = Column(Label(T("nameplateTitle"), 18, Ink, true),
            Label($"{F(ah, "0.0")} {Unit("Ah")}   ·   {F(volts, "0")} {Unit("V")}" +
                (shot.Number("pack_rated_kwh") is decimal kwh ? $"   ·   {F(kwh, "0.0")} {Unit("kWh")}" : "") + "   ·   EE15–EE17", 16, Ink, true));
        if (shot.Cells is { Length: > 0 } cells)
            box.Children.Add(Label(string.Format(T("nameplateGroups"), cells.Length, F(Math.Round(volts / cells.Length, 3), "0.000")), 14, Ink));
        box.Children.Add(Label(T("nameplateHint"), 12, Sub));
        return Box(box);
    }

    private static string Spaced(string raw, int limit = 24) =>
        string.Join(" ", raw.Chunk(4).Take(limit / 4).Select(c => new string(c))) + (raw.Length > limit ? "…" : "");

    private Control StateBox()
    {
        vm.LoadStates();
        var content = Column(Label(T("statesTitle"), 18, Ink, true), Label(T("statesHint"), 13, Sub));
        if (vm.Operation == "captureState")
            content.Children.Add(Row(Label($"{T("captureState")}   {vm.StateProgress.Done} / {vm.StateProgress.Total}", 14, Accent, true),
                Command("cancel", vm.CaptureStateCancelCommand)));
        else if (vm.Online && !vm.Working)
        {
            var buttons = Row();
            foreach (var label in StateReader.Labels)
                buttons.Children.Add(Command("capture_" + label, vm.CaptureStateCommand, label));
            content.Children.Add(buttons);
        }
        foreach (var shot in vm.StateShots.OrderBy(s => Array.IndexOf(StateReader.Labels, s.Label)))
            content.Children.Add(Label($"{T("state_" + shot.Label)}   ·   {shot.At.ToLocalTime().ToString("g", Locale)}   ·   " +
                string.Format(T("statesAnswered"), shot.Values.Count(v => v.Raw.Length > 0), shot.Values.Length), 14, Ink));
        if (vm.StateShots.Count < 2)
        {
            content.Children.Add(Label(T("statesNeedTwo"), 14, Sub));
            return Box(content);
        }
        var rows = StateReader.Compare(vm.StateShots);
        content.Children.Add(Label(string.Format(T("statesResult"), rows.Count(r => r.Kind == StateKind.Changed),
            rows.Count(r => r.Kind == StateKind.Moving), rows.Count(r => r.Kind == StateKind.Same)), 15, Accent, true));
        content.Children.Add(ActionButton(T("statesSave"), () =>
        {
            try
            {
                var folder = Path.Combine(Path.GetDirectoryName(vm.BackupRoot)!, "states");
                Directory.CreateDirectory(folder);
                compareFile = Path.Combine(folder, $"compare-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
                File.WriteAllText(compareFile, StateReader.Csv(vm.Data, rows, vm.Settings.Russian), new System.Text.UTF8Encoding(true));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { compareFile = null; vm.Error(e); }
            RenderPage();
        }));
        if (compareFile != null) content.Children.Add(new TextBox { Name = "CompareFile", Text = compareFile, IsReadOnly = true });
        foreach (var row in rows.Where(r => r.Kind != StateKind.Same).Take(60))
        {
            var name = StateReader.Name(vm.Data, row.Did, vm.Settings.Russian);
            var values = StateReader.Labels.Where(row.Values.ContainsKey)
                .Select(l => $"{T("state_" + l)}: {(row.Values[l].Raw is [var first, ..] ? Spaced(first) : row.Values[l].Issue ?? "—")}");
            content.Children.Add(Label($"{row.Did}{(name == null ? "" : "   " + name)}   ·   {T("stateKind" + row.Kind)}", 13,
                row.Kind == StateKind.Changed ? Ink : Sub, row.Kind == StateKind.Changed));
            content.Children.Add(Label("      " + string.Join("   ·   ", values), 12, Sub));
        }
        return Box(content);
    }
}
