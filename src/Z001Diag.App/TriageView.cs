using Avalonia.Controls;
using Avalonia.Media;
using Z001Diag.Core;

namespace Z001Diag.App;

// rc.9: the diagnostic card (stop / plan / watch), the age of each code from its snapshot, and who complains about whom.
public sealed partial class Shell
{
    private IBrush UrgencyTone(Urgency level)=>level switch
    {
        Urgency.Stop=>Tone(Grade.Poor),
        Urgency.Plan=>Tone(Grade.Attention),
        _=>Accent
    };

    private string Urgent(Urgency level)=>T("urgency"+level);

    internal string AgeText(FaultAge? age)
    {
        if (age is not { Known: true }) return "";
        List<string> parts=[];
        if (age.DaysAgo is double days) parts.Add(days<1 ? T("ageToday") : string.Format(T("ageDays"),Math.Round(days)));
        if (age.KmAgo is decimal km) parts.Add(string.Format(T("ageKm"),Math.Round(km)));
        if (age.LastKm is decimal at) parts.Add(string.Format(T("ageAtKm"),Math.Round(at)));
        if (age.FirstKm is decimal first && age.LastKm is decimal last && last-first>=1)
            parts.Add(string.Format(T("ageFirstKm"),Math.Round(first)));
        if (age.Volts is decimal volts) parts.Add($"12 {T("volts")} {volts:0.0#}");
        if (age.Detection is byte count) parts.Add($"{T("counter")} {count}");
        return string.Join("   ·   ",parts);
    }

    private FaultAge? AgeOf(FaultCheck check,Fault fault)=>
        FaultAge.Of(vm.Data,check.Details.Find(d=>d.Address==fault.Address && d.Code==fault.Code));

    // One line, so the list and the card below keep their room: the three levels, then how many codes have a known age.
    private Control TriageSummary(FaultCheck check,List<TriageItem> card)
    {
        var row=Row(Label(T("triageTitle"),15,Accent,true));
        foreach (var level in new[] { Urgency.Stop, Urgency.Plan, Urgency.Watch })
        {
            int count=card.Count(t=>t.Level==level);
            var item=Label($"{count}  {Urgent(level)}",15,count>0?UrgencyTone(level):Sub,true);
            ToolTip.SetTip(item,T("urgencyHint"+level));
            row.Children.Add(item);
        }
        int aged=check.Codes.Count(c=>(c.IsFault || c.IsHistory) && AgeOf(check,c) is { Known: true });
        int real=check.Codes.Count(c=>c.IsFault || c.IsHistory);
        if (real>0) row.Children.Add(Label(aged>0 ? string.Format(T("agesRead"),aged,real) : T("agesMissing"),12,Sub));
        var panel=Column(row);
        var setup=card.Where(t=>t.Calibration && t.Fault.IsFault).ToList();
        if (setup.Count>0)
            panel.Children.Add(Label(T("calibrationNeeded")+"   "+string.Join("   ·   ",setup.Select(t=>$"{t.Fault.Module} {t.Fault.Sae}")),
                13,Tone(Grade.Attention),true));
        return panel;
    }

    private Control Complaints(FaultCheck check)
    {
        var list=Topology.Of(vm.Data,check,vm.Modules);
        var content=Column(Label(T("complaints"),17,Accent,true),Label(T("complaintsHint"),13,Sub));
        if (list.Count==0) content.Children.Add(Label(T("noComplaints"),14,Sub));
        foreach (var group in list.GroupBy(c=>c.TargetModule??c.Target))
        {
            var first=group.First();
            string state=first.TargetResponded switch { true=>T("targetOnline"), false=>T("targetSilent"), _=>T("targetUnknown") };
            content.Children.Add(Label($"→ {ModuleNames.Title(vm.Data,group.Key,first.TargetAddress??"",vm.Settings.Russian)}" +
                $"{(first.TargetAddress!=null?"   "+first.TargetAddress:"")}   ·   {state}",15,first.TargetResponded==false?Tone(Grade.Poor):Ink,true));
            foreach (var c in group)
                content.Children.Add(Label($"      {c.Fault.Module} {c.Fault.Address}   {c.Fault.Sae}   ·   "+
                    string.Join(", ",c.Fault.Categories.Where(x=>x is "active" or "confirmed" or "pending" or "history").Select(Category))+
                    (c.Ethernet?"   ·   Ethernet":""),13,Sub));
        }
        return Box(content);
    }
}

public sealed partial class Shell
{
    private string? stateFile;

    // rc.9: "copy of state" — software of every module to a CSV file, and what changed since the previous session.
    private Control StateCopy()
    {
        var rows=SoftwareState.Rows(vm.Data,vm.Modules,vm.Fields);
        var content=Column(Row(Label(T("stateCopy"),16,Accent,true),Label(string.Format(T("stateRows"),rows.Count),13,Sub)));
        if (rows.Count>0)
            content.Children.Add(ActionButton(T("stateSave"),()=>
            {
                try
                {
                    var folder=Path.Combine(Path.GetDirectoryName(vm.BackupRoot)!,"states");
                    Directory.CreateDirectory(folder);
                    stateFile=Path.Combine(folder,$"state-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
                    File.WriteAllText(stateFile,SoftwareState.Csv(rows),new System.Text.UTF8Encoding(true));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { stateFile=null; vm.Error(e); }
                RenderPage();
            }));
        if (stateFile!=null) content.Children.Add(new TextBox { Name="StateFile",Text=stateFile,IsReadOnly=true });
        if (vm.SoftwareChanges is { } changes && vm.SoftwareSince is DateTime since)
        {
            content.Children.Add(Label(string.Format(T("stateSince"),DateText(since),changes.Count),14,changes.Count>0?Tone(Grade.Attention):Sub,true));
            foreach (var change in changes.Take(40))
                content.Children.Add(Label($"{change.Address}   {T(change.Kind)}   {change.Did}   {change.Before} → {change.After}",13,Ink));
        }
        return Box(content);
    }
}

public sealed partial class Shell
{
    private int searchKind;
    private string searchValue="";
    private List<ValueMatch>? searchFound;

    // rc.9: "find a value" — what the car's screen shows (tyre pressure, 12 V, a percentage) in every DID read so far.
    private Control ValueSearchBox()
    {
        var results=(vm.Plan?.Results??[]).Concat(vm.Surveys.SelectMany(s=>s.Results)).ToList();
        var content=Column(Label(T("valueSearch"),16,Accent,true),Label(T("valueSearchHint"),13,Sub));
        var kind=new ComboBox { ItemsSource=ValueSearch.Kinds.Select(k=>T("kind_"+k)).ToList(),SelectedIndex=searchKind,Width=220 };
        kind.SelectionChanged+=(_,_)=>searchKind=Math.Max(0,kind.SelectedIndex);
        var value=new TextBox { Text=searchValue,PlaceholderText=T("valueOnScreen"),Width=160,Name="SearchValue" };
        value.TextChanged+=(_,_)=>searchValue=value.Text??"";
        content.Children.Add(Row(kind,value,ActionButton(T("valueFind"),()=>
        {
            searchFound=decimal.TryParse(searchValue.Replace(',','.'),System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,out var number)
                ? ValueSearch.Find(results,ValueSearch.Kinds[searchKind],number) : [];
            RenderPage();
        },results.Count>0)));
        content.Children.Add(Label(string.Format(T("valueSearchScope"),results.Count(r=>r.State=="responded")),12,Sub));
        if (searchFound is { } found)
        {
            if (found.Count==0) content.Children.Add(Label(T("noMatches"),14,Sub));
            foreach (var m in found)
                content.Children.Add(Label($"0x{m.Address:X4} / {m.Did:X4}   ·   {T("bytes")} {m.Offset}" +
                    (m.Width>1?$"–{m.Offset+m.Width-1} {(m.Little?"LE":"BE")}":"")+$"   ×{m.Factor:0.#######}"+
                    (m.Add!=0?$" {m.Add:+0.###;-0.###}":"")+$"   =   {m.Value}"+(m.Places>1?"   ·   "+string.Format(T("valuePlaces"),m.Places):""),
                    13,m.Places>=3?Accent:Ink,m.Places>=3));
        }
        return Box(content);
    }
}
