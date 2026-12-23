using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.App;

public sealed partial class Shell
{
    private bool onlySilent,networkMode,hexCodes,showUntested;
    private string? filterModule,filterKind,chosen;
    private string LanguageKey=>vm.Settings.Russian?"ru":"en";
    private string Category(string key)=>(string)vm.Data.Get("status-bits",key)[LanguageKey]!;
    private string DateText(DateTime time)=>time.ToLocalTime().ToString(vm.Settings.Russian?"dd.MM.yyyy HH:mm":"yyyy-MM-dd HH:mm");
    private string Number(Fault f)=>hexCodes?f.Code:f.Sae;
    private string Caption(Fault c)=>c.Module+" · "+Number(c);

    private Control Tiles(FaultCheck check)
    {
        Button Tile(string label,int count,string? kind)
        {
            var button=ActionButton("",()=>
            {
                if (kind==null) {onlySilent=true;Navigate(2);return;}
                networkMode=false;filterKind=kind;filterModule=null;chosen=null;Navigate(3);
            });
            button.Content=Row(Label(count.ToString(),22,Accent,true),Label(T(label),14,Ink,true));
            button.Background=Surface;
            return button;
        }
        var body=Column(Row(Tile("activeTile",check.Count("active"),"active"),
            Tile("confirmedTile",check.Count("confirmed"),"confirmed"),
            Tile("silentTile",check.Modules.Count(x=>x.State=="no-response"),null),
            Command("compareLast",vm.PreviousCommand)));
        if (vm.Difference is {} diff)
        {
            var lines=Column();
            void Group(string key,List<Fault> faults)
            {
                lines.Children.Add(Label($"{T(key)}   {faults.Count}    "+string.Join("    ",faults.Select(Caption)),14,Sub));
            }
            Group("appeared",diff.Appeared);
            Group("disappeared",diff.Disappeared);
            Group("remainingCodes",diff.Remaining);
            Group("uncertain",diff.Uncertain);
            if (diff.Changed.Count>0)
                lines.Children.Add(Label($"{T("changedStatus")}   {diff.Changed.Count}    "+string.Join("    ",
                    diff.Changed.Select(x=>$"{Caption(x.After)} {string.Join("+",x.Before.Categories.Where(c=>c is "active" or "confirmed" or "pending" or "history").Select(Category))} → "+
                        string.Join("+",x.After.Categories.Where(c=>c is "active" or "confirmed" or "pending" or "history").Select(Category)))),14,Ink));
            body.Children.Add(Box(lines));
        }
        return body;
    }

    private Control FaultView()
    {
        var header=Row(ActionButton(T("codes"),()=>{networkMode=false;RenderPage();},!networkMode),
            ActionButton(T("network"),()=>{networkMode=true;RenderPage();},networkMode));
        if (vm.Online && !vm.Working) header.Children.Add(Command(vm.HasFaults?"repeat":"full",vm.ScanCommand,true));
        if (vm.CanClear) header.Children.Add(ActionButton(T("clearFaults"),()=>ClearDialog()));
        var page=Column(header,Label(T("readOnly"),13,Sub));
        if (vm.Check?.Clears is { Count: >0 }) page.Children.Add(ClearSummary(vm.Check));
        if (vm.Check is not {} check)
        {
            page.Children.Add(Box(Label(T("notChecked"),16,Sub)));
            return page;
        }
        var book=new DtcBook(vm.Data);
        var card=Triage.Card(vm.Data,check,vm.Settings.Russian);
        var triage=card.ToDictionary(t=>t.Fault.Key);
        if (check.State!="complete") page.Children.Add(Label(T("problemRead")+" · "+
            string.Join("   ",check.Modules.Where(m=>!m.Complete && m.Available!=null).Select(m=>m.Module+" "+m.State)),14,Sub));
        if (networkMode)
        {
            page.Children.Add(Complaints(check));
            page.Children.Add(Network(book,check));
            return page;
        }
        string[] modules=check.Codes.Select(c=>c.Module).Distinct().Order().ToArray();
        string[] kinds=vm.Data.Rows("status-bits").Where(x=>x["rule"]!=null).Select(x=>(string)x["id"]!).ToArray();
        if (Array.IndexOf(modules,filterModule)<0) filterModule=null;
        var raw=new CheckBox { Name="RawFaults",Content=T("rawCodes"),IsChecked=hexCodes };
        raw.IsCheckedChanged+=(_,_)=>{hexCodes=raw.IsChecked==true;RenderPage();};
        // Stage 7 note 3: codes whose tests only have not run yet are not faults; they are hidden unless asked for.
        var untested=new CheckBox { Name="UntestedFaults",Content=$"{T("showUntested")} ({check.NotTested})",IsChecked=showUntested };
        untested.IsCheckedChanged+=(_,_)=>{showUntested=untested.IsChecked==true;RenderPage();};
        page.Children.Add(TriageSummary(check,card));
        page.Children.Add(Label($"{T("faultsTotal")} {check.Faults}   ·   {T("historyTotal")} {check.HistoryOnly}   ·   {T("untestedTotal")} {check.NotTested}",15,Ink,true));
        var visible=check.Codes.Where(c=>(filterModule==null||c.Module==filterModule) &&
            (showUntested || !c.NotTested || filterKind!=null) &&
            (filterKind==null||c.Categories.Contains(filterKind))).OrderByDescending(c=>c.Permanent)
            .ThenBy(c=>triage.TryGetValue(c.Key,out var t)?(int)t.Level:3)
            .ThenByDescending(c=>c.Categories.Contains("active")).ThenBy(c=>c.Module).ThenBy(c=>c.Code).ToList();
        page.Children.Add(Row(Select([T("allModules"),..modules],Array.IndexOf(modules,filterModule)+1,
            i=>{filterModule=i==0?null:modules[i-1];RenderPage();},200),
            Select([T("allKinds"),..kinds.Select(Category)],Array.IndexOf(kinds,filterKind)+1,
            i=>{filterKind=i==0?null:kinds[i-1];RenderPage();},240),raw,untested,
            Label($"{visible.Count} / {check.Codes.Count}",14,Sub,true)));
        if (visible.Count==0)
        {
            page.Children.Add(Box(Label(T("noMatches"))));
            return page;
        }
        var selectedFault=visible.Find(f=>f.Key==chosen)??visible[0];
        var list=new ListBox { Name="FaultList", ItemsSource=visible,
            ItemTemplate=new FuncDataTemplate<Fault>((f,_)=>
            {
                // Stage 7 note 1: a recycled container is cleared with null content when a long list scrolls.
                if (f==null) return new TextBlock();
                // Trip 3: the meaning is shown in the list itself, not only in the card.
                var meaning=book.Describe(f.Code,vm.Settings.Russian,f.Module,check.Profile);
                var cell=Column(Row(Label(Number(f),16,Accent,true),Label(f.Module,14,Ink,true),Label(f.Address,12,Sub)),
                    Label(meaning.Meaning,13,meaning.Confidence=="verified"?Ink:Sub),
                    Label(string.Join(" · ",f.Categories.Select(Category)),12,Sub));
                // rc.9: urgency and the age of the code from its snapshot.
                if (triage.TryGetValue(f.Key,out var level))
                    cell.Children.Add(Label(string.Join("   ·   ",new[]{Urgent(level.Level),AgeText(AgeOf(check,f))}.Where(x=>x.Length>0)),12,
                        UrgencyTone(level.Level),level.Level!=Urgency.Watch));
                cell.Spacing=3;
                return cell;
            }),SelectedItem=selectedFault };
        var detail=new ScrollViewer {Name="FaultDetail",HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,Content=FaultCard(book,selectedFault,check)};
        list.SelectionChanged+=(_,_)=>
        {
            if (list.SelectedItem is not Fault fault) return;
            chosen=fault.Key;
            detail.Content=FaultCard(book,fault,check);
            detail.Offset=default;
        };
        var panels = new Grid { ColumnDefinitions = new("38*,16,62*") };
        Grid.SetColumn(detail, 2);
        panels.Children.Add(list);
        panels.Children.Add(detail);
        DockPanel.SetDock(page, Dock.Top);
        page.Margin = new Thickness(0,0,0,12);
        return new DockPanel { Children = { page, panels } };
    }

    private Control FaultCard(DtcBook book,Fault fault,FaultCheck check)
    {
        var desc=book.Describe(fault.Code,vm.Settings.Russian,fault.Module,check.Profile);
        string source=desc.Source=="project"?T("categorySource"):desc.Source;
        bool originalOnly=desc.Original!=null && desc.Text==null;
        var card=Column(Row(Label(Number(fault),22,Accent,true),Label(fault.Module+" · "+fault.Address,15,Sub)),
            Label(desc.Text??desc.Original??T("noDescription"),17,Ink,true),
            Label(source+" · "+T(desc.Confidence)+(originalOnly?" · "+T("unreviewed"):desc.Machine && vm.Settings.Russian?" · "+T("machine"):""),12,Sub),
            Label("FTB "+fault.Code[4..]+" · "+(desc.Failure??T("noDescription")),14,Ink));
        if (desc.Note is string hint) card.Children.Insert(2,Label(hint,14,Accent));
        if (!originalOnly && desc.Original is string original) card.Children.Insert(fault.Sae[0]=='P' ? 1 : 2, Label(original, 14, Sub));
        if (fault.IsFault || fault.IsHistory)
        {
            var item=Triage.Of(vm.Data,book,fault,vm.Settings.Russian,check.Profile);
            card.Children.Insert(1,Label(Urgent(item.Level)+":   "+T(item.Reason),15,UrgencyTone(item.Level),true));
            if (item.Hint!=null) card.Children.Add(Label(T(item.Hint),14,Accent));
            string age=AgeText(AgeOf(check,fault));
            card.Children.Add(Label(age.Length>0 ? T("faultAge")+"   "+age : T("ageUnknown"),14,age.Length>0?Ink:Sub,age.Length>0));
        }
        card.Spacing=8;
        var record=check.Details.Find(d=>d.Address==fault.Address && d.Code==fault.Code);
        if (vm.Online && !vm.Working) card.Children.Add(Command("details",vm.DetailCommand,fault,true));
        if (record!=null)
        {
            void Parts(string title,List<DtcPart> parts)
            {
                card.Children.Add(Label(T(title),15,Accent,true));
                if (parts.Count==0) card.Children.Add(Label(T("notSupported"),13,Sub));
                foreach (var part in parts)
                {
                    string label=part.Name==null?"":T(part.Name)+" ";
                    string? unit=part.Unit switch {"km"=>T("km"),"V"=>T("volts"),"s"=>"",_=>part.Unit};
                    string text=$"{part.Record:X2}   {part.Did}   {label}{part.Value} {unit}   ·   {part.Raw}";
                    card.Children.Add(Label(text,14,Ink));
                    if (part.Provisional) card.Children.Add(Label("P4 · "+T("provisional"),13,Sub));
                    if (part.Problem!=null) card.Children.Add(Label(T(part.Problem),13,Sub));
                }
            }
            Parts("snapshot",record.Snapshots);
            Parts("extended",record.Extended);
            if (record.Detection!=null) card.Children.Add(Label(T("counter")+"   "+record.Detection));
            foreach (string issue in record.Issues) card.Children.Add(Label(issue,13,Sub));
        }
        else if (!vm.Online) card.Children.Add(Label(T("notLoaded"),13,Sub));
        card.Children.Add(Label($"{T("statusBits")}    {fault.Status:X2} / {fault.Available:X2}",14,Accent,true));
        if (fault.Permanent) card.Children.Add(Label($"{Category("permanent")}    {fault.PermanentStatus:X2} / {fault.PermanentMask:X2}",14,Ink));
        var bits=fault.Bits;
        for (int i=0;i<8;i++)
            card.Children.Add(Label($"{i}    {bits[i] switch {true=>"1",false=>"0",_=>"—"}}    {Category("bit-"+i)}"+
                (bits[i]==null?" · "+T("unavailable"):""),13,bits[i]==true?Ink:Sub,bits[i]==true));
        var history=FaultCheck.History(vm.Checks,check.Vin,fault);
        if (history.First is DateTime first)
            card.Children.Add(Label($"{T("firstSeen")}   {DateText(first)}   ·   {T("checks")}   {history.Count}",14,Accent,true));
        var note=new TextBox {Name="UserNote",Text=vm.Notes.Get(fault.Code,()=>vm.Warning="invalid",fault.NoteAddress),MaxLength=4096,
            AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=68};
        card.Children.Add(Label(T("note"),14,Ink,true));
        if (fault.NoteAddress != null && note.Text == null && vm.Notes.Get(fault.Code) is string legacy)
            card.Children.Add(ActionButton(T("copyLegacy"), () => note.Text = legacy));
        card.Children.Add(note);
        card.Children.Add(ActionButton(T("save"),()=>
        {
            try { vm.Notes.Save(fault.Code,note.Text??"",fault.NoteAddress); RenderPage(); }
            catch(Exception e) { vm.Error(e); }
        }));
        return Box(card);
    }

    private Control Network(DtcBook book,FaultCheck check)
    {
        var domains=book.Domains(vm.Modules,check.Codes.Select(c=>(c.Address,c.Code)));
        var panel=Column();
        foreach(var domain in domains.OrderByDescending(x=>x.Silent.Length+x.Lost.Length))
        {
            var content=Column(Row(Label(T(domain.Domain+"Domain"),17,Accent,true),
                Label($"{T("onlineModules")}   {domain.Responded.Length}",14,Sub),
                Label($"{T("silentTile")}   {domain.Silent.Length}",14,Ink,true)),
                Label(string.Join("   ·   ",domain.Responded),13,Sub));
            if (domain.Silent.Length>0) content.Children.Add(Label(T("no-response")+"    "+string.Join(", ",domain.Silent),14,Ink,true));
            if (domain.Lost.Length>0) content.Children.Add(Label(T("lostCodes")+"    "+string.Join("   ·   ",domain.Lost),14,Ink,true));
            panel.Children.Add(Box(content));
        }
        return panel;
    }
}
