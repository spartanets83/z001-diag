using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Shell
{
    private static async Task Deliver(IStorageFile file,Action<Stream> generate)
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            string temp=Path.Combine(folder.FullName,"output");
            await Task.Run(()=>{using var stream=File.Create(temp);generate(stream);});
            await using var input=File.OpenRead(temp);
            await using var target=await file.OpenWriteAsync();
            if(target.CanSeek)target.SetLength(0);
            await input.CopyToAsync(target);
        }
        finally {folder.Delete(true);}
    }

    private async void ImportSession()
    {
        if(vm.Working || vm.Link!=null)return;
        try
        {
            var files=await StorageProvider.OpenFilePickerAsync(new(){Title=T("sessionImport"),
                AllowMultiple=false,FileTypeFilter=[new("ZIP"){Patterns=["*.zip"]}]});
            if(files.Count!=1)return;
            await using var input=await files[0].OpenReadAsync();
            var library=vm.Library;
            var id=await Task.Run(()=>SessionImport.Read(input,library,new Core.Catalog()));
            if(vm.Link==null && !vm.Working)vm.Open(id,false);
            RenderPage();
        }
        catch(Exception ex){vm.Log.Write(Event.FileError,ex);vm.Warning="invalid";RenderPage();}
    }

    private async void SupportBundle()
    {
        try
        {
            var file=await StorageProvider.SaveFilePickerAsync(new(){Title=T("bundle"),SuggestedFileName="Z001-support.zip",DefaultExtension="zip"});
            if(file==null)return;
            var id=vm.Session?.Id??vm.Opened;
            await Deliver(file,output=>{
                SessionProjection? view=null;
                if(id is {} current && File.Exists(vm.Library.Trace(current)))
                {
                    try
                    {
                        using var db=vm.Library.Open(current);
                        view=new(db,vm.Data,true,source:new TraceFile(vm.Library.Trace(current)));
                    }
                    catch(Exception ex){vm.Log.Write(Event.FileError,ex);}
                }
                SessionProjection.Support(output,vm.Data,cards,vm.Log,view);
            });
        }
        catch(Exception ex){vm.Error(ex);}
    }

    private async void PurchaseCheck()
    {
        try
        {
            if (vm.Online && !vm.Working && vm.Check==null) await vm.ScanCommand.ExecuteAsync(true);
            if ((vm.Session?.Id??vm.Opened) is Guid id) ReportDialog(id,purchase:true);
        }
        catch(Exception ex){Failure(ex);}
    }

    internal Window ReportDialog(Guid sessionId,string? only=null,bool purchase=false)
    {
        var dialog=new Window {Title=T("report"),RequestedThemeVariant=ActualThemeVariant,Background=Surface,
            Width=570,Height=405,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var logs=new CheckBox{Content=T("reportLogs")};
        var level=Disclosure.Masked;
        var kind=Select([T("reportFull"),T("purchaseCheck")],purchase?1:0,i=>purchase=i==1);
        kind.IsVisible=only==null;
        var alerts=sessionId==(vm.Session?.Id??vm.Opened)?vm.Alerts:null;
        var choice=Select(T("reportLevels").Split(';'),0,i=>{
            level=(Disclosure)i;
            logs.IsEnabled=level!=Disclosure.Anonymous;
            if(!logs.IsEnabled)logs.IsChecked=false;
        });
        bool saving=false;
        async void Save(string extension)
        {
            if(saving)return;
            saving=true;
            try
            {
                var selected=level;
                var events=logs.IsChecked==true?MediaLogs.Confirmed:MediaLogs.Exclude;
                var file=await dialog.StorageProvider.SaveFilePickerAsync(new(){
                    Title=T("report"),SuggestedFileName=(purchase && extension is "pdf" or "html"?"Z001-purchase-":"Z001-")+$"{selected}.{extension}",DefaultExtension=extension,
                    FileTypeChoices=[new(extension.ToUpperInvariant()){Patterns=["*."+extension]}]});
                if(file==null)return;
                bool russian=vm.Settings.Russian;
                await Deliver(file,output=>{
                    using var session=vm.Library.Open(sessionId);
                    var path=vm.Library.Trace(sessionId);
                    var history=vm.HistoryFor(session.Header(),session.LatestEnergy<Core.EnergyRecord>());
                    var projection=new SessionProjection(session,vm.Data,russian,selected,events,
                        File.Exists(path)?new TraceFile(path):null,history.Count>0?history:null);
                    if(extension is "pdf" or "html")
                    {
                        var report=purchase?Report.Purchase(projection.Data,vm.Data,russian,alerts):new Report(projection.Data,vm.Data,russian);
                        if(extension=="pdf")report.Pdf(output);
                        else output.Write(System.Text.Encoding.UTF8.GetBytes(report.Html()));
                    }
                    else projection.Export(output,extension,session,vm.Data,vm.Notes);
                });
                dialog.Close();
            }
            catch(Exception ex){dialog.Close();Failure(ex);}
            finally {saving=false;}
        }
        var buttons=Row();
        var exports=Row();
        foreach(string format in only==null?new[]{"html","pdf","zip","json","csv","jsonl","pcapng"}:[only])
        {
            if(format is "pcapng" or "jsonl" && !File.Exists(vm.Library.Trace(sessionId)))continue;
            var row=format is "html" or "pdf" || only!=null?buttons:exports;
            row.Children.Add(ActionButton(format.ToUpperInvariant(),()=>Save(format),row==buttons));
        }
        buttons.Children.Add(ActionButton(T("cancel"),dialog.Close));
        logs.IsVisible=only==null;
        dialog.Height=455;
        dialog.Content=new Border{Padding=new Thickness(25),Child=Column(Label(T("report"),19,Ink,true),kind,choice,Label(T("reportPrivacy"),15,Ink),
            Label(T("mediaPrivacy"),14,Sub),logs,buttons,exports)};
        dialog.ShowDialog(this);
        return dialog;
    }
}
