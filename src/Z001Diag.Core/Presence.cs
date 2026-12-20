using System.Collections.Concurrent;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

// Which modules answered in this connection (З7-2, З7-10). A module that stayed silent
// on TesterPresent is not polled again; a declared alternate address is used instead.
public sealed partial class Connection
{
    private readonly ConcurrentDictionary<ushort,bool> presence = new();

    /// <summary>true — answered in this connection, false — silent on TesterPresent, null — not checked yet.</summary>
    public bool? Present(ushort address) => presence.TryGetValue(address, out bool seen) ? seen : null;

    internal void Seen(ushort target, ReadRequest request, IReadOnlyList<DiagReply> replies)
    {
        if (target == ReadOnlyGuard.Functional)
        {
            if (request.Uds is [0x3e, ..])
                foreach (var reply in replies.Where(r => r.Bytes is [0x7e, ..]))
                    presence[reply.Source] = true;
            return;
        }
        if (replies.Any(r => r.Source == target && r.Bytes.Length > 0)) presence[target] = true;
        else if (request.Uds is [0x3e, ..]) presence.TryAdd(target, false);
    }

    private ushort? Alternate(ushort target)
    {
        foreach (var row in data.Rows("modules"))
            if ((string?)row["address"] is { } address && Hex(address) == target && (string?)row["alternate"] is { } other)
                return Hex(other);
        return null;
    }

    /// <summary>The address to read instead of <paramref name="target"/>: itself, or its alternate when it is silent.</summary>
    public ushort Resolve(ushort target)
    {
        if (Present(target) != false) return target;
        return Alternate(target) is { } other && Present(other) == true ? other : target;
    }

    /// <summary>The address to read now. Presence is learnt passively from the module survey of this connection;
    /// only a module with a declared alternate (BECM 0x1635 → BMU 0x1695) whose presence is still unknown
    /// is asked once with TesterPresent, so that a battery read before the first full check does not
    /// time out on a module the car does not have (trip 3, capacity measurement).</summary>
    public async Task<ushort> Locate(ushort target, CancellationToken token)
    {
        if (!Moving && Present(target) == null && Alternate(target) is { } other)
        {
            await Probe(target, token);
            if (Present(target) != true && Present(other) == null) await Probe(other, token);
        }
        return Resolve(target);
    }

    private async Task Probe(ushort address, CancellationToken token)
    {
        try { await ReadAsync(address, ReadRequest.TesterPresent(), token); }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException) { }
        // A probe that ended without any reply leaves the module unknown; treat that as silent for this connection.
        presence.TryAdd(address, false);
    }
}
