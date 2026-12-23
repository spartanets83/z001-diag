using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Z001Diag.Core;

namespace Z001Diag.App;

// Stage 7, trip 3: short conclusions for the traction battery and the 12 V battery, shown right after a check
// (overview), on the battery health page and on the 12 V page. Same rows as the pre-purchase report.
public sealed partial class Shell
{
    internal SummaryText Summary => new(T, (value, format) => F(value, format), symbol => Unit(symbol));

    internal decimal? NominalKwh() => (decimal?)vm.Passport?.Capacity ??
        (decimal?)vm.Data.Rows("packs").FirstOrDefault(p => p["id"]?.ToString() == "zeekr001-2024-qilin-100")?["nominal_kwh"];

    internal IReadOnlyList<BatteryConclusion> Conclusions(bool high = true, bool low = true)
    {
        var faults = vm.Check?.Codes;
        var list = new List<BatteryConclusion?>();
        if (high) list.Add(BatterySummary.HighVoltage(vm.Battery, vm.Capacity, NominalKwh(), faults, Summary,
            SelfTests.Evaluate(vm.Data, vm.Check)));
        if (low) list.Add(BatterySummary.LowVoltage(vm.Battery, faults, Summary));
        return list.OfType<BatteryConclusion>().ToList();
    }

    private Control? ConclusionsBox(bool high = true, bool low = true)
    {
        var items = Conclusions(high, low);
        if (items.Count == 0) return null;
        var panel = Column(Label(T("sumTitle"), 19, Ink, true));
        panel.Name = "BatteryConclusions";
        foreach (var item in items)
        {
            panel.Children.Add(Row(Label(T("sumBattery_" + item.Battery), 17, Accent, true),
                Label(T(item.Level.ToString()), 15, Tone(item.Level), true)));
            panel.Children.Add(Label(item.Verdict, 15, Ink, true));
            var table = new Grid { ColumnDefinitions = new("220,*"), Margin = new Thickness(0, 2, 0, 6) };
            int line = 0;
            foreach (var row in item.Rows)
            {
                table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var name = Label(row.Label, 14, Sub);
                name.Margin = new Thickness(0, 3, 12, 3);
                var value = Label(row.Note == null ? row.Value : row.Value + "   ·   " + row.Note, 14,
                    row.Level == Grade.Unknown ? Ink : Tone(row.Level), row.Level is Grade.Attention or Grade.Poor);
                value.Margin = new Thickness(0, 3);
                value.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetRow(name, line);
                Grid.SetRow(value, line);
                Grid.SetColumn(value, 1);
                table.Children.Add(name);
                table.Children.Add(value);
                line++;
            }
            panel.Children.Add(table);
        }
        panel.Children.Add(Label(T("sumHint"), 12, Sub));
        return Box(panel);
    }
}
