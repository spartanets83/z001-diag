using Avalonia.Controls;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

// Changes since the previous check of the same vehicle (alerts on the overview and in the purchase report).
public sealed partial class Workspace
{
    internal List<Alert>? Alerts;
    internal DateTime? AlertsSince;
    internal List<Change>? SoftwareChanges;
    internal DateTime? SoftwareSince;

    internal CheckState? CurrentState() => Check == null && Record == null ? null :
        new(Passport?.Date ?? DateTime.UtcNow, Passport?.Odometer, Check, Record);

    internal void RefreshAlerts()
    {
        Alerts = null;
        AlertsSince = null;
        SoftwareChanges = null;
        try
        {
            if (CurrentState() is not { } now || (Session?.Id ?? Opened) is not Guid id) return;
            var all = Library.List(e => Log.Write(Event.FileError, e)).ToList();
            var current = all.FirstOrDefault(s => s.Id == id);
            if (current == null || !FaultCheck.SameVehicle(current.Vin, current.Vin)) return;
            foreach (var summary in all.Where(s => s.Id != id && s.Demo == current.Demo && s.Started < current.Started &&
                         FaultCheck.SameVehicle(s.Vin, current.Vin)).OrderByDescending(s => s.Started))
            {
                using var db = Library.Open(summary.Id);
                var check = CheckStorage.Load(db).FirstOrDefault();
                var energy = db.LatestEnergy<EnergyRecord>();
                var passport = db.Passport<Passport>();
                // rc.9: software and part numbers against the latest earlier session of the same car ("copy of state").
                if (SoftwareChanges == null && passport != null && Passport != null && FaultCheck.SameVehicle(passport.Vin, Passport.Vin) &&
                    passport.Vin == Passport.Vin)
                {
                    var fields = db.Readings<Field>().AsEnumerable().Reverse().DistinctBy(f => (f.Address, f.Did)).ToList();
                    SoftwareChanges = Inspection.Compare(Data, passport, Passport, db.Modules<Module>(), Modules, fields, Fields)
                        .Where(c => c.Kind is "updated" or "replaced" or "appeared" or "disappeared").ToList();
                    SoftwareSince = summary.Started;
                }
                if (check == null && energy == null) continue;
                Alerts = Watch.Compare(now, new(summary.Started, passport?.Odometer, check, energy));
                AlertsSince = summary.Started;
                return;
            }
        }
        catch (Exception e) { Log.Write(Event.FileError, e); }
    }
}

public sealed partial class Shell
{
    internal string AlertText(Alert alert)
    {
        string N(decimal? v, string format = "0.##") => F(v, format);
        string items = alert.Items is { Length: > 0 } list ? "   " + string.Join(", ", list.Take(12)) + (list.Length > 12 ? " …" : "") : "";
        return alert.Key switch
        {
            "odometerBack" => $"{T("alert_odometerBack")}   {N(alert.Before, "0")} → {N(alert.After, "0")} {Unit("km")}",
            "newFaults" or "goneFaults" => $"{T("alert_" + alert.Key)}   {alert.Items?.Length}{items}",
            "sohDrop" => $"{T("alert_sohDrop")}   {N(alert.Before)} → {N(alert.After)} %",
            "capacityDrop" => $"{T("alert_capacityDrop")}   {N(alert.Before, "0.#")} → {N(alert.After, "0.#")} {Unit("Ah")}",
            "spreadGrowth" => $"{T("alert_spreadGrowth")}   {N(alert.Before, "0")} → {N(alert.After, "0")} {Unit("mV")}",
            "weakCell" => $"{T("alert_weakCell")} #{alert.Cell}   {N(alert.Before, "0.#")} → {N(alert.After, "0.#")} {Unit("mV")}",
            "supplyDrop" or "supplyLow" => $"{T("alert_" + alert.Key)}   {N(alert.Before)} → {N(alert.After)} {Unit("V")}",
            _ => T(alert.Key)
        };
    }

    private Control? AlertsBox()
    {
        if (vm.Alerts is not { } alerts || vm.AlertsSince is not DateTime since) return null;
        var box = Column(Label($"{T("alertsTitle")} · {since.ToLocalTime().ToString("g", Locale)}", 17, Accent, true));
        if (alerts.Count == 0) box.Children.Add(Label(T("alertsNone"), 15, Sub));
        foreach (var alert in alerts.OrderByDescending(a => a.Level))
            box.Children.Add(Label(AlertText(alert), 15, Tone(alert.Level), alert.Level != Grade.Normal));
        return Box(box);
    }
}
