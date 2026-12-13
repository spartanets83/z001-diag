namespace Z001Diag.Protocols;

/// <summary>One instance per connection. The request executor owns this timeline.</summary>
public sealed class RequestLoad
{
    private readonly Queue<(long Time, ushort[] Dids)> recent = new();
    private readonly long minimumGap;
    private readonly int parkedLimit;
    private readonly int movingLimit;

    public RequestLoad(long minimumGapUs = 10_000, int parkedPerSecond = 30, int movingPerSecond = 10)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumGapUs, 10_000);
        if (parkedPerSecond is < 1 or > 30 || movingPerSecond is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(parkedPerSecond));
        minimumGap = minimumGapUs;
        parkedLimit = parkedPerSecond;
        movingLimit = Math.Min(movingPerSecond, parkedLimit);
    }

    private long? last;
    public long RequiredDelayUs(long now, bool moving, ReadOnlySpan<ushort> dids)
    {
        if (last > now)
            throw new ArgumentOutOfRangeException(nameof(now));
        while (recent.TryPeek(out var oldest) && now - oldest.Time >= 1_000_000)
            recent.Dequeue();
        long delay = last.HasValue ? Math.Max(0, minimumGap - (now - last.Value)) : 0;
        int limit = moving ? movingLimit : parkedLimit;
        if (recent.Count >= limit)
            delay = Math.Max(delay, 1_000_000 - (now - recent.ElementAt(recent.Count - limit).Time));
        if (moving)
        {
            foreach (ushort did in dids)
            {
                var previous = recent.Where(entry => entry.Dids.Contains(did)).TakeLast(2).ToArray();
                if (previous.Length == 2)
                    delay = Math.Max(delay, 1_000_000 - (now - previous[0].Time));
            }
        }
        return delay;
    }

    public void Record(long now, bool moving, ReadOnlySpan<ushort> dids)
    {
        if (RequiredDelayUs(now, moving, dids) != 0)
            throw new GuardViolation("Request would exceed SAFE-05.");
        recent.Enqueue((now, dids.ToArray()));
        last = now;
    }
}
