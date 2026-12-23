using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Adb;

namespace Z001Diag.App;

public record MediaSnapshot(MultimediaReport Report,List<Measurement> Values);
public sealed partial class Workspace
{
    internal MediaSnapshot? Media;
    internal string MediaFilter="";
    internal int MediaHours=24;
    internal AdbClient? Dh;
    [RelayCommand]
    internal async Task ReadMedia()
    {
        if(!Settings.AdbEnabled || SelectedDevice<0 || Dh is not {} client || AdbWork!=null)return;
        var db=Session;
        using var stop=AdbWork=new();
        stop.CancelAfter(TimeSpan.FromSeconds(90));
        AdbStatus="adbBusy";
        Changed?.Invoke();
        try
        {
            var report=await client.InspectAsync(TimeSpan.FromHours(MediaHours),MediaFilter,stop.Token);
            var properties=Data.Rows("vhal").SelectMany(r=>r["areas"]!.AsArray().Select(area=>
                new Property(r["id"]!.ToString(),r["property"]!.ToString(),(int)area!,r["unit"]!.ToString()))).ToArray();
            var values=await client.VehicleAsync(properties,stop.Token);
            if(client!=Dh || db!=Session)return;
            Media=new(report,values);
            db?.SaveMultimedia(Media);
            AdbStatus=values.Any(v=>v.Reason=="adbCut") || report.Fields.Any(f=>f.Reason=="adbCut")?
                "adbCut":report.Partial || values.Any(v=>v.Reason!=null)?"adbPartial":"adbDone";
        }
        catch(OperationCanceledException){AdbStatus="adbCancelled";}
        catch(Exception){AdbStatus="adbFailed";}
        finally {AdbWork=null;Changed?.Invoke();}
    }
    // Stage 7: full read-only backup of the DHU (with root when the device has it) into a folder next to the sessions; never part of an export or report.
    internal BackupResult? Backup;
    internal BackupProgress? BackupState;
    internal bool BackupStorage=true;
    internal string BackupRoot=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Paths.Sessions).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar))!,"backups");

    [RelayCommand]
    internal async Task BackupMedia()
    {
        if(!Settings.AdbEnabled || SelectedDevice<0 || Dh is not {} client || AdbWork!=null)return;
        using var stop=AdbWork=new();
        AdbStatus="adbBusy";
        Backup=null;
        BackupState=new("backupRoot",0,1,0,null);
        Changed?.Invoke();
        var folder=Path.Combine(BackupRoot,AdbClient.BackupName(DateTime.UtcNow));
        try
        {
            var progress=new Progress<BackupProgress>(p=>{if(client==Dh){BackupState=p;Changed?.Invoke();}});
            Backup=await client.BackupAsync(folder,BackupStorage,progress,stop.Token);
            AdbStatus=Backup.Partial?"backupPartial":"backupSaved";
        }
        catch(OperationCanceledException){AdbStatus="adbCancelled";}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write(Z001Diag.Storage.Event.FileError,e);
            AdbStatus="backupFailed";
        }
        finally {AdbWork=null;BackupState=null;Changed?.Invoke();}
    }

    internal Device[] Devices=[];
    internal int SelectedDevice=-1;
    internal string AdbStatus="adbOff";
    internal CancellationTokenSource? AdbWork;

    internal void StopAdb()
    {
        AdbWork?.Cancel();
        Dh=null;
        Devices=[];
        SelectedDevice=-1;
        AdbStatus=Settings.AdbEnabled?"adbReady":"adbOff";
    }

    internal void ConfigureAdb(bool enabled,string? path)
    {
        Settings.AdbEnabled=enabled;
        Settings.AdbPath=string.IsNullOrWhiteSpace(path)?null:path;
        StopAdb();
        Save();
    }

    [RelayCommand]
    internal async Task FindDevices()
    {
        if(!Settings.AdbEnabled || AdbWork!=null)return;
        StopAdb();
        using var stop=AdbWork=new();
        var client=Dh=new(Settings.AdbPath);
        client.Audited+=a=>{
            if(client==Dh)trace?.Multimedia(a.Template,a.Exit,a.Size,a.Hash);
        };
        AdbStatus="adbBusy";
        Changed?.Invoke();
        try
        {
            var result=await client.DiscoverAsync(stop.Token);
            if(client!=Dh)return;
            Devices=result.Devices.ToArray();
            AdbStatus=result.Status switch
            {
                Outcome.Ok=>Devices.Length==0?"adbEmpty":"adbChoose",
                Outcome.Missing=>"adbMissing",Outcome.Cancelled=>"adbCancelled",
                Outcome.Timeout or Outcome.Limit=>"adbCut",_=>"adbFailed"
            };
        }
        catch(Exception e) when(e is OperationCanceledException or ArgumentException or IOException)
        {AdbStatus=stop.IsCancellationRequested?"adbCancelled":"adbFailed";}
        finally {AdbWork=null;Changed?.Invoke();}
    }

    internal void ChooseDevice(int index)
    {
        if(AdbWork!=null || index<0 || index>=Devices.Length)return;
        var device=Devices[index];
        SelectedDevice=Dh?.Select(device.Serial)==true?index:-1;
        AdbStatus=SelectedDevice>=0?"adbSelected":device.State=="unauthorized"?"adbUnauthorized":"adbOffline";
        Changed?.Invoke();
    }
}

public sealed partial class Shell
{
    internal string MediaDate(DateTime at)=>at.ToLocalTime().ToString("g",Locale);

    private Control Multimedia()
    {
        var path=new TextBox{Text=vm.Settings.AdbPath,PlaceholderText=T("adbPath"),Width=440};
        var enabled=new CheckBox{Content=T("adbEnable"),IsChecked=vm.Settings.AdbEnabled};
        var root=Column(Label(T("adbGuide"),15,Sub),
            new TextBox{Text=T("adbDownload"),IsReadOnly=true},enabled,
            Row(path,ActionButton(T("save"),()=>vm.ConfigureAdb(enabled.IsChecked==true,path.Text))));
        if(vm.Settings.AdbEnabled)
        {
            if(vm.AdbWork==null)root.Children.Add(Command("adbFind",vm.FindDevicesCommand,primary:true));
            else root.Children.Add(ActionButton(T("cancel"),()=>vm.AdbWork?.Cancel()));
            root.Children.Add(Label(T(vm.AdbStatus),16,Ink,true));
            for(int i=0;i<vm.Devices.Length;i++)
            {
                int index=i;
                root.Children.Add(ActionButton($"#{i+1} {(vm.Devices[i].IsDhu?"DHU":"USB")} · {T("adb_"+vm.Devices[i].State)}",
                    ()=>vm.ChooseDevice(index),i==vm.SelectedDevice));
            }
        }
        if(vm.SelectedDevice>=0 && vm.AdbWork==null && vm.Opened==null)
        {
            root.Children.Add(Label(T("mediaPrivacy"),14,Sub));
            var search=new TextBox{Width=280,MaxLength=256,Text=vm.MediaFilter,PlaceholderText=T("adbFilter")};
            search.TextChanged+=(_,_)=>vm.MediaFilter=search.Text??"";
            int[] hours=[1,24,168];
            root.Children.Add(Row(search,Select(T("adbPeriods").Split(';'),Array.IndexOf(hours,vm.MediaHours),
                i=>vm.MediaHours=hours[i],150),Command("adbRead",vm.ReadMediaCommand,primary:true)));
        }
        if(vm.SelectedDevice>=0 && vm.Opened==null) root.Children.Add(BackupPanel());
        if(vm.Media is {} media)
        {
            root.Children.Add(Label(T("adbSnapshot")+" · "+MediaDate(media.Report.At),19,Ink,true));
            foreach(var item in media.Values)
            {
                var title=item.Key=="SOC_DHU"?T("adbSoc"):item.Key=="TIRE_PRESSURE"?T("adbWheels").Split(';')[item.Area switch{1=>0,2=>1,4=>2,_=>3}]:item.Key;
                var text=item.Reason==null?F(item.Value)+" "+Unit(item.Unit):T(item.Reason);
                root.Children.Add(Label($"{title}   {text}   ·   {item.Source}   {MediaDate(item.At)}",14,Ink));
                if(item.Cached)root.Children.Add(Label(T("adbCached"),14,Sub));
                foreach(var diagnostic in item.Diagnostics??[])
                    root.Children.Add(Label($"{diagnostic.Source} · {T("adbUnknown")} · {T(diagnostic.Detail)} {(diagnostic.Cut?T("adbCut"):"")}\n{diagnostic.Text}",14,Sub));
                if(item.Key=="SOC_DHU")
                    root.Children.Add(Label($"SOC BMS · DoIP 4801   {F(vm.Battery?.Number("hv_soc"))} %   ·   {T("adbBuffers")}",14,Sub));
                if(item.Key=="PERF_ODOMETER")
                {
                    var field=vm.Fields.FirstOrDefault(f=>f.Did==vm.Data.Get("identity","sea")["odometer"]!.ToString() &&
                        f.Unit?.Trim()=="km" && !f.Missing && f.Nrc==null);
                    var peer=field!=null && decimal.TryParse(field.Value,out var km)?new Measurement(item.Key,0,"km",km,field.At,"DoIP "+field.Did,null):null;
                    var delta=item.Difference(peer,TimeSpan.FromMinutes(3));
                    root.Children.Add(Label(delta==null?T("adbNoPeer"):$"{peer!.Source}   {F(peer.Value)} {Unit("km")}   Δ {F(delta)} {Unit("km")}",14,Sub));
                }
            }
            root.Children.Add(Label(T("adbTires"),14,Sub));
            foreach(var item in media.Report.Fields.Concat(media.Report.Events))
                root.Children.Add(Label($"{MediaDate(item.At)} · {item.Source}   {item.Value??T(item.Reason??"adbNoData")}",14,Ink));
        }
        return Box(root);
    }

    private Control BackupPanel()
    {
        var panel=Column(Label(T("backupTitle"),19,Ink,true),Label(T("backupHint"),14,Sub),Label(T("backupPrivacy"),13,Sub));
        panel.Name="DhuBackup";
        if(vm.AdbWork==null)
        {
            var storage=new CheckBox{Content=T("backupWithStorage"),IsChecked=vm.BackupStorage};
            storage.IsCheckedChanged+=(_,_)=>vm.BackupStorage=storage.IsChecked==true;
            panel.Children.Add(Row(Command("backupStart",vm.BackupMediaCommand,primary:true),storage));
        }
        if(vm.BackupState is {} state)
            panel.Children.Add(Label($"{T(state.Stage)}   {state.Done} / {state.Total}   ·   {F(Math.Round(state.Bytes/1048576m,1),"0.#")} {Unit("MB")}   ·   {state.Current}",14,Accent,true));
        if(vm.Backup is {} done)
        {
            panel.Children.Add(Label($"{T(done.Partial?"backupPartial":"backupSaved")}   ·   {done.Items.Count} {T("backupFiles")}   ·   " +
                $"{F(Math.Round(done.Bytes/1073741824m,2),"0.##")} {Unit("GB")}" + (done.Errors>0?$"   ·   {T("backupErrors")} {done.Errors}":""),15,done.Partial?Sub:Ink,true));
            panel.Children.Add(Label(T(done.Root?"backupRootYes":"backupRootNo"),14,done.Root?Ink:Sub));
            if(done.Skipped.Count>0)panel.Children.Add(Label($"{T("backupSkipped")} {done.Skipped.Count}",13,Sub));
            panel.Children.Add(new TextBox{Text=done.Folder,IsReadOnly=true,Name="BackupFolder"});
        }
        panel.Margin=new Avalonia.Thickness(0,12,0,0);
        return panel;
    }
}
