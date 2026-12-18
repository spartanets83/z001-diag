using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Shell
{
    internal Window ReportDialog(Guid sessionId)
    {
        var dialog=new Window {Title=T("report"),RequestedThemeVariant=ActualThemeVariant,Background=Surface,Width=570,Height=355,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var logs=new CheckBox{Content=T("reportLogs")};
        var level=Disclosure.Masked;
        var choice=Select(T("reportLevels").Split(';'),0,i=>{
            level=(Disclosure)i;
            logs.IsEnabled=level!=Disclosure.Anonymous;
            if(!logs.IsEnabled)logs.IsChecked=false;
        });
        bool saving=false;
        async void Save(bool pdf)
        {
            if(saving)return;
            saving=true;
            try
            {
                var selected=level;
                var events=logs.IsChecked==true?MediaLogs.Confirmed:MediaLogs.Exclude;
                var extension=pdf?"pdf":"html";
                var file=await dialog.StorageProvider.SaveFilePickerAsync(new(){
                    Title=T("report"),SuggestedFileName=$"Z001-{selected}.{extension}",DefaultExtension=extension,
                    FileTypeChoices=[new(extension.ToUpperInvariant()){Patterns=["*."+extension]}]});
                if(file==null)return;
                bool russian=vm.Settings.Russian;

                using var bytes=await Task.Run(()=>{
                    using var session=vm.Library.Open(sessionId);
                    var path=vm.Library.Trace(sessionId);
                    var history=vm.HistoryFor(session.Header(),session.LatestEnergy<Core.EnergyRecord>());
                    var projection=new SessionProjection(session,vm.Data,russian,selected,events,
                        File.Exists(path)?new TraceFile(path):null,history.Count>0?history:null);
                    var report=new Report(projection.Data,vm.Data,russian);
                    var buffer=new MemoryStream();
                    if(pdf)report.Pdf(buffer);
                    else buffer.Write(System.Text.Encoding.UTF8.GetBytes(report.Html()));
                    buffer.Position=0;
                    return buffer;
                });
                await using var target=await file.OpenWriteAsync();
                if(target.CanSeek)target.SetLength(0);
                await bytes.CopyToAsync(target);
                dialog.Close();
            }
            catch(Exception ex){dialog.Close();Failure(ex);}
            finally {saving=false;}
        }
        dialog.Content=new Border{Padding=new Thickness(25),Child=Column(Label(T("report"),19,Ink,true),choice,Label(T("reportPrivacy"),15,Ink),
            Label(T("mediaPrivacy"),14,Sub),logs,Row(ActionButton("HTML",()=>Save(false),true),
            ActionButton("PDF",()=>Save(true),true),ActionButton(T("cancel"),dialog.Close)))};
        dialog.ShowDialog(this);
        return dialog;
    }
}
