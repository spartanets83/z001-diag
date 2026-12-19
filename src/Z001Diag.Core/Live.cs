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
    public volatile bool Paused;
    public TimeSpan Period { get; private set; } = TimeSpan.FromSeconds(2);
    public async Task Run(IEnumerable<Parameter> selected, Action<Observation> receive, CancellationToken token)
    {
        var signals = selected.DistinctBy(x=>x.Id).ToArray();
        if (signals.Length is <1 or >40) throw new ArgumentOutOfRangeException(nameof(selected));
        var groups = signals.GroupBy(p=>(p.Target,p.Did)).ToArray();
        var elapsed = Stopwatch.StartNew();
        var refresh = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromHours(8))
        {
            token.ThrowIfCancellationRequested();
            var cycle = elapsed.Elapsed;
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
                IReadOnlyList<DiagReply> replies;
                try { replies = await link.ReadAsync(group.Key.Target,ReadRequest.Identifiers(group.Key.Did),token).ConfigureAwait(false); }
                catch (GuardViolation ex) when (ex.Message==nameof(Step.Moving) && (link.Moving || link.AwaitingIdentity || link.SpeedLost)) { continue; }
                var bytes = replies.FirstOrDefault()?.Bytes;
                var at = DateTime.UtcNow;
                long ms = elapsed.ElapsedMilliseconds;
                foreach (var p in group)
                {
                    var reading = link.DecodeSignal(p.Row,bytes is [0x62,_,_,..] ? bytes[3..] : null,
                        bytes is [0x7f,0x22,var code] ? code : null);
                    await link.ObserveSafety(p.Target,p.Did,reading).ConfigureAwait(false);
                    receive(new(at,ms,p,reading));
                }
            }
            var rest = TimeSpan.FromMilliseconds(link.Moving ? 510 : 100) - (elapsed.Elapsed-cycle);
            if (rest > TimeSpan.Zero) await Task.Delay(rest,token).ConfigureAwait(false);
            if (!Paused) Period = elapsed.Elapsed-cycle;
        }
    }
}
