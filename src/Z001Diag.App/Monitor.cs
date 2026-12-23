using System.Collections.Concurrent;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    internal Guid? Opened;
    internal readonly HashSet<string> Selection = [];
    internal readonly ConcurrentQueue<Sample> Updates = [];
    internal LivePoll? Monitor;
    internal bool Drive;
    internal bool Joint;
    internal bool RecordLive=true;
    internal bool CheckFaults=true;
    internal bool ExtendedConsent;
    internal bool ConfirmPark;
    internal int Marks;
    internal int PageOffset;
    internal string? Exported;
    internal string[] Presets = ["battery","charge","supply","drive","chassis","climate","accel"];

    internal void Choose(string name)
    {
        Joint=name=="accel";
        Selection.Clear();
        Selection.UnionWith(name=="custom" ? Settings.Custom : Data.Get("live","demo")[name]!.AsArray().Select(n=>n!.ToString()));
        Changed?.Invoke();
    }

    private async Task<FaultCheck> Snapshot(CancellationToken token)
    {
        var link = Link!;
        var db = Session!;
        if (Modules.Count==0)
        {
            var discovery=new Inspection(Data,link,link.Vin,link.Gateway,Profile);
            Passport=await discovery.Run(false,token);
            Modules=discovery.Modules;
            foreach (var m in Modules) db.Module(m.Address,m);
            db.Passport(Passport);
            db.Identify(link.Vin,Passport.Profile);
        }
        var profile = Passport?.Profile ?? Profile ?? "sea";
        var check = new FaultCheck(db.BeginCheck(link.Vin,profile),link.Vin,profile,DateTime.UtcNow);
        CheckStorage.Attach(db,reader!,check.Id,()=>check);
        try { await reader!.Scan(check,Modules,token); }
        finally { db.SaveCheck(check.Id,check,check.State); }
        Check=check;
        return check;
    }

    private async Task After(FaultCheck? before)
    {
        if (before==null) return;
        if (!Online || Link!.Moving || Link.Status.Volts < Safety.Stop) { Warning="deferred"; return; }
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await Link.Refresh(limit.Token);
        if (Link.Stop) { Warning="deferred"; return; }
        Difference=FaultCheck.Compare(before,await Snapshot(limit.Token));
        ReloadChecks();
    }

    [RelayCommand(IncludeCancelCommand=true)]
    private async Task ObserveAsync(CancellationToken token)
    {
        if (Working || Link is not {} link || Session is not {} db || Selection.Count is <1 or >40) return;
        var chosen=Parameter.List(Data,Demo).Where(p=>Selection.Contains(p.Id)).ToList();
        if (chosen.Count==0) return;
        Working=true;
        Warning="";
        Operation="observe";
        Updates.Clear();
        Marks=0;
        Monitor=new(link){Together=Joint};
        Changed?.Invoke();
        FaultCheck? before=null;
        try
        {
            await link.Driving(Drive);
            if (CheckFaults)
            {
                if (!link.Moving) before=await Snapshot(token);
                else Warning="deferred";
            }
            var extended=chosen.Where(p=>p.Extended).Select(p=>p.Target).Distinct().ToList();
            if (!link.Moving && extended.Count>0) await link.BeginExtended(extended.Single(),ExtendedConsent,ConfirmPark,token);
            var poll=Monitor;
            trace?.Compact(true);
            await Task.Run(async () =>
            {
                var batch = new List<Sample>();
                var flush=System.Diagnostics.Stopwatch.StartNew();
                void SaveSample(Sample sample)
                {
                    if (RecordLive) batch.Add(sample);
                    Updates.Enqueue(sample);
                    while (Updates.Count>4000) Updates.TryDequeue(out _);
                    if (RecordLive && flush.ElapsedMilliseconds>=1000)
                    {
                        trace?.Flush();
                        db.Record(batch);
                        batch.Clear();
                        flush.Restart();
                    }
                }
                try
                {
                    await poll.Run(chosen,item=>
                    {
                        if (Interlocked.Exchange(ref Marks,0)>0)
                            SaveSample(new(item.At,item.Milliseconds,"@","","","","event"));
                        var reading=item.Reading;
                        string value=reading.Value is IEnumerable<object?> array ? string.Join("|",array)
                            : Convert.ToString(reading.Value,CultureInfo.InvariantCulture)??"";
                        SaveSample(new(item.At,item.Milliseconds,item.Signal.Id,value,item.Signal.Unit,reading.Raw,reading.Status.ToString()));
                    },token);
                }
                finally { trace?.Flush(); if (batch.Count>0) db.Record(batch); }
            },token);
        }
        catch (OperationCanceledException) when(token.IsCancellationRequested) { }
        catch (Exception ex) { Error(ex); }
        finally
        {
            try { trace?.Compact(false); }
            catch(Exception ex) { Error(ex); }
            Monitor=null;
            try { await link.EndExtended(); await After(before); }
            catch(Exception ex) { Error(ex); }
            ExtendedConsent=ConfirmPark=false;
            Finish();
        }
    }

    public Sample[] Playback(int offset)
    {
        if (Working || (Session==null && Opened==null)) return [];
        using var db=Library.Open(Session?.Id??Opened!.Value);
        PageOffset=Math.Max(0,offset);
        return db.Samples(PageOffset,500).ToArray();
    }

    public async Task Export()
    {
        if (Working || (Session==null && Opened==null)) return;
        var id=Session?.Id??Opened!.Value;
        var file=Path.Combine(Paths.Sessions,$"Z001-{Guid.NewGuid():N}.csv");
        try
        {
            await Task.Run(() =>
            {
                using var db=Library.Open(id);
                using var output=new StreamWriter(file);
                var projection=new Reports.SessionProjection(db,Data,Settings.Russian);
                db.ExportCsv(output,projection.Project);
            });
            Exported=file;
            Changed?.Invoke();
        }
        catch(Exception ex) { Error(ex); }
    }
}
