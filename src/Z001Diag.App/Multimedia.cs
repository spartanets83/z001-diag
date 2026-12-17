using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Adb;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    internal AdbClient? Dh;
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
        return Box(root);
    }
}
