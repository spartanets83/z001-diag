using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.App;

/// <summary>rc.10: what the user chose in the clearing dialog. Confirmed is the consent tick: parked in P, on, not charging.</summary>
public sealed record ClearRequest(IReadOnlyCollection<string> Modules,bool Confirmed);

public sealed partial class Workspace
{
    public bool CanClear => Online && !Working && reader!=null && Session!=null && Check is {} check &&
        check.Modules.Any(m=>FaultReader.Stored(check,m.Address).Length>0);

    /// <summary>
    /// rc.10: clears the chosen modules and then reads all modules again into a new check. The check before clearing stays
    /// in the session with its snapshots; the new one keeps the list of what was cleared and how each module answered.
    /// </summary>
    [RelayCommand(IncludeCancelCommand=true)]
    private async Task ClearAsync(ClearRequest request,CancellationToken token)
    {
        if (!CanClear || !request.Confirmed || request.Modules.Count==0 || Link is not {} link || reader is not {} faults ||
            Session is not {} db || Check is not {} before) return;
        Working=true; Warning=""; Operation="clearing"; Difference=null;
        FaultCheck? after=null;
        bool failed=false;
        long last=Environment.TickCount64;
        faults.Progress=value=>
        {
            Progress=value;
            if (Environment.TickCount64-last<500) return;
            last=Environment.TickCount64;
            Changed?.Invoke();
        };
        Changed?.Invoke();
        try
        {
            await link.ReadyToClear(true,request.Confirmed,token);
            after=new(db.BeginCheck(before.Vin,before.Profile),before.Vin,before.Profile,DateTime.UtcNow);
            CheckStorage.Attach(db,faults,after.Id,()=>after);
            faults.Cleared=_=>db.SaveCheck(after.Id,after,after.State);
            await faults.Clear(before,after,request.Modules,request.Confirmed,token);
            Progress=null; Operation="scan";
            Changed?.Invoke();
            await faults.Scan(after,Modules,token);
            await faults.Snapshots(after,detail=>db.SaveDetails(after.Id,detail.Address,detail.Code,detail),token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Warning="cancelled"; }
        catch (GuardViolation e) when (e.Message=="SAFE-03") { Warning="clearNotReady"; }
        catch (Exception e)
        {
            Error(e);
            failed=true;
        }
        finally
        {
            faults.Cleared=null;
            if (after?.Clears is { Count: > 0 }) Conclude(before,after,db);
            if (failed && !Online) await CloseConnection();
            Finish();
        }
    }

    private void Conclude(FaultCheck before,FaultCheck after,Storage.Session db)
    {
        try
        {
            if (after.State=="active") after.State="partial";
            Check=after;
            db.SaveCheck(after.Id,after,after.State);
            for (int i=0;i<Modules.Count;i++)
            {
                if (after.Modules.Find(m=>m.Address==Modules[i].Address)?.Available==null) continue;
                Modules[i]=Modules[i] with { Errors=after.Codes.Count(c=>c.Address==Modules[i].Address && c.IsFault) };
                db.Module(Modules[i].Address,Modules[i]);
            }
            if (Passport!=null)
            {
                Passport=Passport with { Errors=Modules.Sum(m=>m.Errors??0) };
                db.Passport(Passport);
            }
            ReloadChecks();
            Difference=FaultCheck.Compare(before,after);
            RefreshAlerts();
        }
        // What was cleared is saved after every module, so a failure here loses no result of clearing.
        catch (Exception e) { Log.Write(Storage.Event.FileError,e); }
    }
}

public sealed partial class Shell
{
    private sealed record Choice(CheckedModule Module,bool Allowed,bool Default,string[] Notes);

    private List<Choice> Choices(FaultCheck check)
    {
        var card=Triage.Card(vm.Data,check,vm.Settings.Russian);
        List<Choice> list=[];
        foreach (var module in check.Modules)
        {
            var codes=FaultReader.Stored(check,module.Address);
            if (codes.Length==0) continue;
            int active=codes.Count(c=>c.Categories.Contains("active"));
            bool safety=module.Domain=="safety", stop=card.Any(t=>t.Fault.Address==module.Address && t.Level==Urgency.Stop);
            bool allowed=FaultReader.Backed(check,module.Address);
            List<string> notes=[];
            if (!allowed) notes.Add(T("clearNoBackup"));
            if (active>0) notes.Add(T("clearActive"));
            if (safety) notes.Add(T("clearSafety"));
            else if (stop) notes.Add(T("clearStop"));
            list.Add(new(module,allowed,allowed && active==0 && !safety && !stop,notes.ToArray()));
        }
        return list;
    }

    // By default only the modules whose codes are all in memory are chosen: an active code comes back at once, and its
    // first snapshot is worth more than an empty list. The user may choose any module that has a saved copy.
    internal Window? ClearDialog()
    {
        if (!vm.CanClear || vm.Check is not {} check) return null;
        var dialog=new Window { Title=T("clearTitle"),RequestedThemeVariant=ActualThemeVariant,Background=Surface,
            Width=760,Height=680,MinWidth=560,MinHeight=480,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var consent=new CheckBox { Name="ClearConsent",Content=new TextBlock { Text=T("clearConsent"),TextWrapping=TextWrapping.Wrap,Foreground=Ink } };
        var count=Label("",14,Sub,true);
        var boxes=new List<(CheckBox Box,Choice Choice)>();
        Button start=null!;
        void Update()
        {
            int selected=boxes.Count(b=>b.Box.IsChecked==true);
            count.Text=string.Format(T("clearCount"),selected);
            start.IsEnabled=selected>0 && consent.IsChecked==true;
        }
        start=ActionButton(T("clearStart"),()=>
        {
            var request=new ClearRequest(boxes.Where(b=>b.Box.IsChecked==true).Select(b=>b.Choice.Module.Address).ToArray(),consent.IsChecked==true);
            dialog.Close();
            if (vm.ClearCommand.CanExecute(request)) vm.ClearCommand.Execute(request);
        },true);
        start.Name="ClearStart";
        var list=Column();
        foreach (var choice in Choices(check))
        {
            var codes=FaultReader.Stored(check,choice.Module.Address);
            int active=codes.Count(c=>c.Categories.Contains("active"));
            var text=Column(Label($"{ModuleNames.Title(vm.Data,choice.Module.Module,choice.Module.Address,vm.Settings.Russian)}   {choice.Module.Address}   ·   "+
                    string.Format(T("clearCodes"),active,codes.Length-active),14,Ink,true),
                Label(string.Join("   ",codes.Select(Number)),12,Sub));
            if (choice.Notes.Length>0) text.Children.Add(Label(string.Join("   ·   ",choice.Notes),12,Tone(Grade.Attention),true));
            text.Spacing=2;
            var box=new CheckBox { Name="Clear"+choice.Module.Address,Content=text,IsEnabled=choice.Allowed,IsChecked=choice.Default };
            box.IsCheckedChanged+=(_,_)=>Update();
            boxes.Add((box,choice));
            list.Children.Add(box);
        }
        consent.IsCheckedChanged+=(_,_)=>Update();
        void All(bool on) { foreach (var (box,choice) in boxes) box.IsChecked=on && choice.Allowed; }
        Update();
        var top=Column(Label(T("clearTitle"),19,Ink,true),Label(T("clearWarn"),14,Ink),
            Row(ActionButton(T("clearAll"),()=>All(true)),ActionButton(T("clearNone"),()=>All(false)),count));
        var bottom=Column(consent,Row(start,ActionButton(T("cancel"),dialog.Close)));
        bottom.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(top,Dock.Top);
        DockPanel.SetDock(bottom,Dock.Bottom);
        dialog.Content=new Border { Padding=new Thickness(25),Child=new DockPanel { Children={ top,bottom,
            new ScrollViewer { Margin=new Thickness(0,12,0,0),Content=list,
                HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } } };
        dialog.ShowDialog(this);
        return dialog;
    }

    // One line, so the list of faults keeps its room.
    private Control ClearSummary(FaultCheck check)
    {
        var clears=check.Clears!;
        int Count(string state)=>clears.Count(c=>c.State==state);
        bool trouble=clears.Any(c=>c.State!="cleared");
        return Row(Label(string.Format(T("clearSummary"),DateText(clears[0].At),Count("cleared"),Count("returned"),
                clears.Count-Count("cleared")-Count("returned")),14,trouble?Tone(Grade.Attention):Accent,true),
            ActionButton(T("clearDetails"),()=>ClearResults(check)));
    }

    internal Window ClearResults(FaultCheck check)
    {
        var list=Column();
        foreach (var item in check.Clears??[])
        {
            string Codes(string[] codes)=>string.Join("  ",codes.Select(c=>hexCodes?c:DtcBook.Sae(c)));
            string answer=item.Nrc is byte nrc ? $"   ·   NRC {nrc:X2}" : item.Nack is byte nack ? $"   ·   NACK {nack:X2}" : "";
            var body=Column(Label($"{ModuleNames.Title(vm.Data,item.Module,item.Address,vm.Settings.Russian)}   {item.Address}   ·   {T("clearState_"+item.State)}{answer}",
                14,item.State=="cleared"?Accent:item.State is "empty"?Sub:Tone(Grade.Attention),true));
            if (item.Before.Length>0) body.Children.Add(Label($"{T("clearBefore")}   {Codes(item.Before)}",12,Sub));
            if (item.After is { Length: >0 } left) body.Children.Add(Label($"{T("clearAfter")}   {Codes(left)}",12,Ink));
            body.Spacing=2;
            list.Children.Add(body);
        }
        var dialog=new Window { Title=T("clearDetails"),RequestedThemeVariant=ActualThemeVariant,Background=Surface,
            Width=760,Height=600,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var top=Column(Label(T("clearDetails"),19,Ink,true),Label(T("clearAdvice"),14,Ink));
        var bottom=ActionButton(T("close"),dialog.Close,true);
        bottom.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(top,Dock.Top);
        DockPanel.SetDock(bottom,Dock.Bottom);
        dialog.Content=new Border { Padding=new Thickness(25),Child=new DockPanel { Children={ top,bottom,
            new ScrollViewer { Margin=new Thickness(0,12,0,0),Content=list,
                HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } } };
        dialog.ShowDialog(this);
        return dialog;
    }
}
