using System.Globalization;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public sealed partial class AdbClient
{
    public async Task<MultimediaReport> InspectAsync(TimeSpan period,string filter="",CancellationToken token=default)
    {
        if(period<=TimeSpan.Zero || period>TimeSpan.FromDays(365) || filter.Length>256)
            throw new ArgumentOutOfRangeException(nameof(period));
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(60));
        List<Field> fields=[],events=[];
        bool partial=false;
        var at=DateTime.UtcNow;
        async Task<string?> Fetch(string key,Request request,Func<string,string?>? parse=null,bool log=false)
        {
            string source=string.Join(" ",request.Build("MASK").Skip(2));
            Output response=budget.IsCancellationRequested?new(Outcome.Cancelled):await ReadAsync(request,budget.Token);
            var raw=response.Text.Trim();
            var value=response.Status==Outcome.Ok && raw.Length>0?(parse==null?raw:parse(raw)):null;
            string? reason=response.Truncated?"adbCut":response.Status switch
            {
                Outcome.Ok=>string.IsNullOrWhiteSpace(value)?"adbNoData":null,
                Outcome.Denied=>"adbOffline",Outcome.Cancelled=>token.IsCancellationRequested?"adbCancelled":"adbCut",
                _=>"adbFailed"
            };
            if(reason!=null)partial=true;
            if(!log || reason!=null)fields.Add(new(key,source,DateTime.UtcNow,value is {Length:>4096}?value[..4096]:value,reason));
            if(log && value!=null)
            {
                foreach(string entry in value.Split('\n').TakeLast(2000))
                {
                    if(!entry.Contains(filter,StringComparison.OrdinalIgnoreCase))continue;
                    if(key=="errors" && !Regex.IsMatch(entry,@"\s[EF]\s",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))continue;
                    if(key=="dropbox" && !entry.Contains("anr",StringComparison.OrdinalIgnoreCase) &&
                        !entry.Contains("crash",StringComparison.OrdinalIgnoreCase))continue;
                    var date=EventTime(entry,at);
                    if(date==null || date<at-period || date>at.AddMinutes(5))continue;
                    events.Add(new(key,source,date.Value,entry.Length>1024?entry[..1024]:entry,null));
                }
            }
            return value;
        }
        static string? Line(string raw,string prefix)=>raw.Split('\n').Select(s=>s.Trim()).FirstOrDefault(s=>s.StartsWith(prefix,StringComparison.Ordinal));
        await Fetch("model",new(Query.Property,"ro.product.model"));
        await Fetch("fingerprint",new(Query.Property,"ro.build.fingerprint"));
        await Fetch("zeekr",new(Query.Property,"ro.zeekr.os.version"));
        await Fetch("build",new(Query.Property,"ro.build.display.id"));
        await Fetch("android",new(Query.Property,"ro.build.version.release"));
        await Fetch("patch",new(Query.Property,"ro.build.version.security_patch"));
        await Fetch("uptime",new(Query.Uptime));
        await Fetch("memory",new(Query.File,"/proc/meminfo"),s=>string.Join("\n",s.Split('\n').Where(l=>l.StartsWith("MemTotal:",StringComparison.Ordinal)||l.StartsWith("MemAvailable:",StringComparison.Ordinal))));
        await Fetch("kernel",new(Query.File,"/proc/version"));
        await Fetch("disk",new(Query.Disk));
        for(int i=0;i<8;i++)
        {
            string path="/sys/class/thermal/thermal_zone"+i.ToString(CultureInfo.InvariantCulture);
            var type=await Fetch("zone"+i,new(Query.File,path+"/type"));
            if(type==null)break;
            await Fetch("temp"+i,new(Query.File,path+"/temp"),s=>decimal.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out var n)?
                (n/1000).ToString("0.###",CultureInfo.InvariantCulture)+" °C":null);
        }
        var packages=await Fetch("packages",new(Query.Packages,Versions:true),s=>string.Join("\n",s.Split('\n')
            .Where(line=>line.StartsWith("package:com.android.",StringComparison.Ordinal) || line.StartsWith("package:com.zeekr.",StringComparison.Ordinal))));
        foreach(var package in new[]{"com.android.car","com.android.systemui","com.android.settings","com.zeekr.launcher"})
        {
            if(packages!=null && !packages.Split('\n').Any(l=>l.Split(' ')[0]=="package:"+package))continue;
            await Fetch(package,new(Query.Package,package),s=>Line(s,"versionName=")??Line(s,"versionCode="));
        }
        await Fetch("crash",new(Query.Log,"crash",Count:500,Detailed:true),log:true);
        await Fetch("errors",new(Query.Log,"main",Count:1000,Detailed:true),log:true);
        await Fetch("dropbox",new(Query.Dropbox),log:true);
        token.ThrowIfCancellationRequested();
        return new(at,fields,events.OrderByDescending(e=>e.At).Take(200).ToList(),partial);
    }

    private static DateTime? EventTime(string line,DateTime now)
    {
        if(line.Length<18)return null;
        bool full=line[4]=='-';
        string text=full && line.Length>=19?line[..19]:now.ToLocalTime().Year.ToString(CultureInfo.InvariantCulture)+"-"+line[..18];
        if(!DateTime.TryParseExact(text,new[]{"yyyy-MM-dd HH:mm:ss.fff","yyyy-MM-dd HH:mm:ss"},
            CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var stamp))return null;
        if(!full && stamp.ToUniversalTime()>now.AddDays(1))stamp=stamp.AddYears(-1);
        return stamp.ToUniversalTime();
    }
}
