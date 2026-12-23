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
    /// <summary>rc.11, LIVE-08: read the identifiers of one module in one request, so current and voltage belong to the
    /// same moment. A refusal or an answer of an unexpected length returns to single reads for the rest of the recording.</summary>
    public bool Together { get; init; }
    public bool Combined { get; private set; }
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
        int silentCycles = 0, lost = 0;
        bool split = false;
        var lengths = new Dictionary<(ushort,ushort),int>();
        var elapsed = Stopwatch.StartNew();
        var refresh = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromHours(8))
        {
            token.ThrowIfCancellationRequested();
            var cycle = elapsed.Elapsed;
            int asked = 0, answered = 0;
            HashSet<(ushort,ushort)> done = [];
            foreach (var group in groups)
            {
                if (refresh.ElapsedMilliseconds >= 1500 || link.AwaitingIdentity && !link.Moving && !link.SpeedLost)
                {
                    await link.Refresh(token).ConfigureAwait(false);
                    refresh.Restart();
                }
                if (link.Status.Volts < link.Safety.Stop) throw new InvalidOperationException(nameof(Step.Stopped));
                if (link.AwaitingIdentity && !link.IsSpeed(group.Key.Target,group.Key.Did)) continue;
                if (Paused || link.SpeedLost || link.Moving && !group.All(p=>p.DriveSafe && !p.Extended && link.CanDrive(targets[group.Key],p.Did))) continue;
                if (group.Any(p=>p.Extended) && !link.HasExtended(group.Key.Target)) continue;
                if (link.IsSpeed(group.Key.Target,group.Key.Did))
                {
                    var speed=await link.Signal("vddm_speed",token).ConfigureAwait(false);
                    foreach(var p in group) receive(new(DateTime.UtcNow,elapsed.ElapsedMilliseconds,p,speed));
                    continue;
                }
                if (!Polled(group.Key)) continue;
                ushort target = targets[group.Key];
                if (done.Contains(group.Key)) continue;
                if (Together && !split && link.CanProbe(target))
                {
                    // Only identifiers already read one by one in this recording: their length is known from the car itself.
                    var mates = groups.Where(g=>targets[g.Key]==target && Polled(g.Key) && lengths.ContainsKey(g.Key) && !g.Any(p=>p.Extended) &&
                            (!link.Moving || g.All(p=>p.DriveSafe && link.CanDrive(target,p.Did))))
                        .DistinctBy(g=>g.Key.Did).Take(8).ToArray();
                    if (mates.Length>1 && mates.Contains(group))
                    {
                        byte[]? joint;
                        try { joint = (await link.ReadAsync(target,ReadRequest.Identifiers(mates.Select(g=>g.Key.Did).ToArray()),token).ConfigureAwait(false)).FirstOrDefault()?.Bytes; }
                        catch (GuardViolation ex) when (ex.Message==nameof(Step.Moving) && (link.Moving || link.AwaitingIdentity || link.SpeedLost)) { continue; }
                        asked++;
                        var moment = DateTime.UtcNow;
                        long stamp = elapsed.ElapsedMilliseconds;
                        if (joint is { Length: > 0 }) answered++;
                        if (Split(joint,mates.Select(g=>(g.Key.Did,lengths[g.Key])).ToArray()) is { } parts)
                        {
                            Combined = true;
                            lost = 0;
                            for (int i=0;i<mates.Length;i++)
                            {
                                done.Add(mates[i].Key);
                                foreach (var p in mates[i])
                                {
                                    var reading = link.DecodeSignal(Decoder.ForModule(p.Row,target.ToString("X4")),parts[i]);
                                    await link.ObserveSafety(target,p.Did,reading).ConfigureAwait(false);
                                    receive(new(moment,stamp,p,reading));
                                }
                            }
                            continue;
                        }
                        // A refusal or another layout: single reads until the end of this recording. Silence is tried again first.
                        split = joint is { Length: > 0 } || ++lost >= 3;
                        if (split) Combined = false;
                        continue;
                    }
                }
                IReadOnlyList<DiagReply> replies;
                try { replies = await link.ReadAsync(target,ReadRequest.Identifiers(group.Key.Did),token).ConfigureAwait(false); }
                catch (GuardViolation ex) when (ex.Message==nameof(Step.Moving) && (link.Moving || link.AwaitingIdentity || link.SpeedLost)) { continue; }
                var bytes = replies.FirstOrDefault()?.Bytes;
                asked++;
                if (bytes is { Length: > 0 }) answered++;
                if (bytes is [0x62,_,_,_,..]) lengths[group.Key] = bytes.Length-3;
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

    private static byte[][]? Split(byte[]? answer,(ushort Did,int Length)[] parts)
    {
        if (answer is not [0x62,..] || answer.Length!=1+parts.Sum(p=>2+p.Length)) return null;
        var result = new byte[parts.Length][];
        int at = 1;
        for (int i=0;i<parts.Length;i++)
        {
            if ((answer[at]<<8 | answer[at+1])!=parts[i].Did) return null;
            result[i] = answer.AsSpan(at+2,parts[i].Length).ToArray();
            at += 2+parts[i].Length;
        }
        return result;
    }
}
