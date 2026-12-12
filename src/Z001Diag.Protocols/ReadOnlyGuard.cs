using System.Buffers.Binary;
using System.Collections.Frozen;

namespace Z001Diag.Protocols;

public enum HazardAction { Caution, Block }
public readonly record struct Hazard(ushort Target, ushort Did, HazardAction Action);
public readonly record struct OperationContext(
    bool Active, bool Research = false, bool Consent = false, bool ExtendedPurpose = false,
    bool? StationaryInPark = null, bool ParkingConfirmed = false, bool Moving = false);

public sealed class GuardViolation(string reason) : Exception(reason);

public sealed class ReadOnlyGuard
{
    // Safety constants are independent of vehicle profiles and local overrides.
    public const ushort Functional = 0x1fff;
    private readonly FrozenDictionary<(ushort, ushort), HazardAction> rules;
    private readonly Action<string> rejected;
    private readonly FrozenSet<(ushort, ushort)> driveSafe;

    public ReadOnlyGuard(IEnumerable<Hazard> hazards, Action<string> rejected,
        IEnumerable<(ushort Target, ushort Did)>? trustedDriveSafe = null)
    {
        this.rejected = rejected ?? throw new ArgumentNullException(nameof(rejected));
        driveSafe = (trustedDriveSafe ?? []).ToFrozenSet();
        Hazard[] minimum = [new(0x1301, 0xee13, HazardAction.Block), new(0x1301, 0xee14, HazardAction.Block)];
        rules = hazards.Concat(minimum)
            .SelectMany(h => new[] { h, h with { Target = Functional } })
            .GroupBy(h => (h.Target, h.Did))
            .ToFrozenDictionary(g => g.Key, g => g.All(h => h.Action == HazardAction.Caution)
                ? HazardAction.Caution : HazardAction.Block);
    }

    public void Validate(ReadOnlySpan<byte> frame, bool udp, ushort tester, OperationContext operation)
    {
        if (frame.Length < 8 || frame[0] != 2 || frame[1] != 0xfd ||
            BinaryPrimitives.ReadUInt32BigEndian(frame[4..]) != frame.Length - 8 ||
            tester is < 0x0e00 or > 0x0fff)
            Reject("Invalid DoIP envelope or tester address.");

        ushort type = BinaryPrimitives.ReadUInt16BigEndian(frame[2..]);
        var payload = frame[8..];
        bool allowed = type switch
        {
            1 or 0x4001 or 0x4003 => udp && payload.IsEmpty,
            2 => udp && payload.Length == 6,
            3 => udp && payload.Length == 17,
            5 => !udp && payload.Length == 7 && Address(payload) == tester && payload[2..].IndexOfAnyExcept((byte)0) < 0,
            8 => !udp && payload.Length == 2 && Address(payload) == tester,
            0x8001 => !udp && payload.Length >= 6 && Address(payload) == tester &&
                AllowedUds(Address(payload[2..]), payload[4..], operation),
            _ => false
        };
        if (!allowed)
            Reject($"DoIP 0x{type:X4} request rejected by read-only policy.");
    }

    private bool AllowedUds(ushort target, ReadOnlySpan<byte> uds, OperationContext op)
    {
        if (!op.Active || target is < 0x1000 or > Functional)
            return false;
        bool parked = !op.Moving && (op.StationaryInPark ?? op.ParkingConfirmed);
        if (op.Moving && uds[0] != 0x22)
            return uds.SequenceEqual(new byte[] { 0x10, 1 }) && target != Functional;
        switch (uds[0])
        {
            case 0x22:
            case 0x24:
                if (uds.Length is < 3 or > 17 || uds.Length % 2 == 0 ||
                    (uds[0] == 0x24 && !(op.Research && parked && uds.Length == 3)))
                    return false;
                for (int i = 1; i < uds.Length; i += 2)
                {
                    ushort did = Address(uds[i..]);
                    if (op.Moving && (target == Functional || !driveSafe.Contains((target, did))))
                        return false;
                    if (rules.TryGetValue((target, did), out var action) &&
                        !(action == HazardAction.Caution && op.Research && parked && op.Consent))
                        return false;
                }
                return true;
            case 0x19:
                return uds.Length == (uds[1] switch
                {
                    1 or 2 => 3,
                    3 or 0x0a or 0x0b or 0x0c or 0x0d or 0x0e or 0x14 or 0x15 => 2,
                    4 or 6 => 6,
                    0x17 => 4,
                    0x18 or 0x19 => 7,
                    _ => -1
                });
            case 0x3e:
                return uds.Length == 2 && uds[1] is 0 or 0x80;
            case 0x10:
                return target != Functional && uds.Length == 2 &&
                    (uds[1] == 1 || (uds[1] == 3 && parked && op.ExtendedPurpose && op.Consent));
            default:
                return false;
        }
    }

    private static ushort Address(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private void Reject(string reason)
    {
        rejected(reason);
        throw new GuardViolation(reason);
    }
}
