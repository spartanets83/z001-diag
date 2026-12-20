using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public enum Query { State,Serial,Property,Uptime,Disk,File,ExecFile,Packages,Package,Dropbox,Log,CarDump,CarValue,CarConfig,
    AllProperties,Settings,Features,PackagePath,AllDumps,CarConfigs,AllLogs,AllPackages,Apk,Storage }
public sealed record Request(Query Kind,string? Name=null,int? Area=null,int? Count=null,bool Detailed=false,bool Versions=false)
{
    internal string[] Build(string serial)
    {
        if(Name!=null && Kind is not (Query.Property or Query.File or Query.ExecFile or Query.Package or Query.Log or Query.CarValue or Query.CarConfig
                or Query.Settings or Query.PackagePath or Query.Apk) || Name==null && Kind is Query.Settings or Query.PackagePath or Query.Apk
            || Area!=null && Kind!=Query.CarValue || Count!=null && Kind!=Query.Log ||
            Detailed && Kind is not (Query.Packages or Query.Log) || Versions && Kind!=Query.Packages)
            throw new ArgumentException(nameof(Request));
        static string Number(int value)=>value.ToString(CultureInfo.InvariantCulture);
        string[] tail=Kind switch
        {
            Query.State=>["get-state"],
            Query.Serial=>["get-serialno"],
            Query.Property=>["shell","getprop",Name!],
            Query.Uptime=>["shell","uptime"],
            Query.Disk=>["shell","df","-h"],
            Query.File or Query.ExecFile=>[Kind==Query.File?"shell":"exec-out","cat",Name!],
            Query.Packages=>["shell","pm","list","packages",..Detailed?new[]{"-f"}:[],..Versions?new[]{"--show-versioncode"}:[]],
            Query.Package=>["shell","dumpsys","package",Name!],
            Query.Dropbox=>["shell","dumpsys","dropbox","--print"],
            Query.Log=>["shell","logcat","-d",..Name==null?Array.Empty<string>():["-b",Name],
                ..Count is int count?new[]{"-t",Number(count)}:[],..Detailed?new[]{"-v","threadtime"}:[]],
            Query.CarDump=>["shell","dumpsys","car_service"],
            Query.CarValue=>["shell","cmd","car_service","get-property-value",Name!,..Area is int area?new[]{Number(area)}:[]],
            Query.CarConfig=>["shell","cmd","car_service","get-carpropertyconfig",Name!],
            Query.AllProperties=>["shell","getprop"],
            Query.Settings=>["shell","settings","list",Name!],
            Query.Features=>["shell","pm","list","features"],
            Query.PackagePath=>["shell","pm","path",Name!],
            Query.AllDumps=>["shell","dumpsys"],
            Query.CarConfigs=>["shell","cmd","car_service","get-carpropertyconfig"],
            Query.AllLogs=>["shell","logcat","-d","-b","all"],
            Query.AllPackages=>["shell","pm","list","packages","-f","-u","--show-versioncode"],
            Query.Apk=>["exec-out","cat",Name!],
            Query.Storage=>["exec-out","tar","-cf","-","/sdcard/"],
            _=>throw new ArgumentException(nameof(Kind))
        };
        return ["-s",serial,..tail];
    }
}
