using System.Diagnostics;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Core;
public sealed record Observation(DateTime At, long Milliseconds, Parameter Signal, Reading Reading);
public sealed class Statistics
{
    public decimal? Minimum { get; private set; }
    public decimal? Maximum { get; private set; }
    public decimal? Mean => count==0 ? null : sum/count;
    public Observation? Last { get; private set; }
    private long count;
    private decimal sum;
    public bool Stale(DateTime now,TimeSpan period) => Last==null || now-Last.At > 3*period;
    public void Add(Observation item)
    {
        if (item.Reading.Status != ReadingStatus.Value) return;
        Last = item;
        if (item.Reading.Value is not decimal number) return;
        Minimum = Math.Min(number,Minimum??number);
        Maximum = Math.Max(number,Maximum??number);
        sum+=number;
        count++;
    }
}

public sealed class LivePoll(Connection link)
{
    public const string Absent = "Absent", NoAnswer = "NoAnswer";
    public const int SilentLimit = 10;
    public volatile bool Paused;
    public TimeSpan Period { get; private set; } = TimeSpan.FromSeconds(2);
    public async Task Run(IEnumerable<Parameter> selected, Action<Observation> receive, CancellationToken token)
    {
        var signals = selected.DistinctBy(x=>x.Id).ToArray();
        if (signals.Length is <1 or >40) throw new ArgumentOutOfRangeException(nameof(selected));
        var groups = signals.GroupBy(p=>(p.Target,p.Did)).ToArray();
        // З7-10: read a silent module's alternate, skip modules that stayed silent, stop when nothing answers.
        var targets = new Dictionary<(ushort,ushort),ushort>();
        foreach (var group in groups)
            targets[group.Key] = link.IsSpeed(group.Key.Target,group.Key.Did) ? group.Key.Target
                : await link.Locate(group.Key.Target,token).ConfigureAwait(false);
        bool Polled((ushort,ushort) key) => !link.IsSpeed(key.Item1,key.Item2) && link.Present(targets[key])!=false;
        if (!groups.Any(g=>Polled(g.Key)) && groups.Any(g=>!link.IsSpeed(g.Key.Target,g.Key.Did)))
            throw new InvalidOperationException(Absent);
        int silentCycles = 0;
        var elapsed = Stopwatch.StartNew();
        var refresh = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromHours(8))
        {
            token.ThrowIfCancellationRequested();
            var cycle = elapsed.Elapsed;
            int asked = 0, answered = 0;
            foreach (var group in groups)
            {
                if (refresh.ElapsedMilliseconds >= 1500 || link.AwaitingIdentity && !link.Moving && !link.SpeedLost)
                {
                    await link.Refresh(token).ConfigureAwait(false);
                    refresh.Restart();
                }
                if (link.Status.Volts < link.Safety.Stop) throw new InvalidOperationException(nameof(Step.Stopped));
                if (link.AwaitingIdentity && !link.IsSpeed(group.Key.Target,group.Key.Did)) continue;
                if (Paused || link.SpeedLost || link.Moving && !group.All(p=>p.DriveSafe && !p.Extended && link.CanDrive(p.Target,p.Did))) continue;
                if (group.Any(p=>p.Extended) && !link.HasExtended(group.Key.Target)) continue;
                if (link.IsSpeed(group.Key.Target,group.Key.Did))
                {
                    var speed=await link.Signal("vddm_speed",token).ConfigureAwait(false);
                    foreach(var p in group) receive(new(DateTime.UtcNow,elapsed.ElapsedMilliseconds,p,speed));
                    continue;
                }
                if (!Polled(group.Key)) continue;
                ushort target = targets[group.Key];
                IReadOnlyList<DiagReply> replies;
                try { replies = await link.ReadAsync(target,ReadRequest.Identifiers(group.Key.Did),token).ConfigureAwait(false); }
                catch (GuardViolation ex) when (ex.Message==nameof(Step.Moving) && (link.Moving || link.AwaitingIdentity || link.SpeedLost)) { continue; }
                var bytes = replies.FirstOrDefault()?.Bytes;
                asked++;
                if (bytes is { Length: > 0 }) answered++;
                var at = DateTime.UtcNow;
                long ms = elapsed.ElapsedMilliseconds;
                foreach (var p in group)
                {
                    var reading = link.DecodeSignal(Decoder.ForModule(p.Row,target.ToString("X4")),bytes is [0x62,_,_,..] ? bytes[3..] : null,
                        bytes is [0x7f,0x22,var code] ? code : null);
                    await link.ObserveSafety(target,p.Did,reading).ConfigureAwait(false);
                    receive(new(at,ms,p,reading));
                }
            }
            silentCycles = asked > 0 && answered == 0 ? silentCycles + 1 : asked > 0 ? 0 : silentCycles;
            if (silentCycles >= SilentLimit) throw new InvalidOperationException(NoAnswer);
            var rest = TimeSpan.FromMilliseconds(link.Moving ? 510 : 100) - (elapsed.Elapsed-cycle);
            if (rest > TimeSpan.Zero) await Task.Delay(rest,token).ConfigureAwait(false);
            if (!Paused) Period = elapsed.Elapsed-cycle;
        }
    }
}
