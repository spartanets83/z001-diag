using System.Buffers.Binary;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public sealed class GuardTests
{
    private static readonly OperationContext Active = new(true);
    private static readonly OperationContext Research = new(true, true, true, true, true);
    private readonly List<string> failures = [];
    private ReadOnlyGuard Guard => new([new(0x1601, 0xd928, HazardAction.Caution)], failures.Add, [(0x1601, 1)]);

    private static byte[] Frame(int type, byte[] payload)
    {
        byte[] frame = new byte[8 + payload.Length];
        frame[0] = 2;
        frame[1] = 0xfd;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)type);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), payload.Length);
        payload.CopyTo(frame, 8);
        return frame;
    }

    private static byte[] Diagnostic(byte[] uds, ushort target = 0x1601) =>
        Frame(0x8001, [14, 128, (byte)(target >> 8), (byte)target, .. uds]);

    [Fact]
    public void EveryDoipTypeHasAnExplicitDisposition()
    {
        var guard = Guard;
        Dictionary<int, byte[]> legal = new()
        {
            [1] = [],
            [2] = new byte[6],
            [3] = new byte[17],
            [5] = [14, 128, 0, 0, 0, 0, 0],
            [8] = [14, 128],
            [0x4001] = [],
            [0x4003] = [],
            [0x8001] = [14, 128, 22, 1, 0x22, 0, 1]
        };
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            bool accepted = legal.TryGetValue(i, out var payload);
            byte[] frame = Frame(i, payload ?? []);
            bool udp = i is 1 or 2 or 3 or 0x4001 or 0x4003;
            if (accepted)
                guard.Validate(frame, udp, 0xe80, Active);
            else
                Assert.Throws<GuardViolation>(() => guard.Validate(frame, udp, 0xe80, Active));
        }
        Assert.Equal(65536 - legal.Count, failures.Count);
    }

    [Fact]
    public void AllServiceAndSubfunctionBytesAreChecked()
    {
        var guard = Guard;
        for (int sid = 0; sid < 256; sid++)
        {
            for (int sub = 0; sub < 256; sub++)
            {
                byte[] uds = [(byte)sid, (byte)sub];
                int size = sid switch
                {
                    0x22 or 0x24 => 3,
                    0x19 when sub is 1 or 2 => 3,
                    0x19 when sub is 4 or 6 => 6,
                    0x19 when sub == 23 => 4,
                    0x19 when sub is 24 or 25 => 7,
                    _ => 2
                };
                Array.Resize(ref uds, size);
                bool allowed = sid switch
                {
                    0x22 or 0x24 => true,
                    0x10 => sub is 1 or 3,
                    0x3e => sub is 0 or 128,
                    0x19 => sub is 1 or 2 or 3 or 4 or 6 or >= 10 and <= 14 or 20 or 21 or 23 or 24 or 25,
                    _ => false
                };
                var frame = Diagnostic(uds);
                if (allowed)
                    guard.Validate(frame, false, 0xe80, Research);
                else
                    Assert.Throws<GuardViolation>(() => guard.Validate(frame, false, 0xe80, Research));
            }
        }
    }

    [Fact]
    public void HazardsSessionsMotionAndOperationLifetime()
    {
        var guard = Guard;
        void Check(bool allowed, byte[] uds, OperationContext op, ushort target = 0x1601)
        {
            var frame = Diagnostic(uds, target);
            if (allowed) guard.Validate(frame, false, 0xe80, op);
            else Assert.Throws<GuardViolation>(() => guard.Validate(frame, false, 0xe80, op));
        }
        Check(false, [0x22, 0, 1, 0xee, 0x13], Research, ReadOnlyGuard.Functional);
        Check(false, [0x22, 0xee, 0x14], Research, 0x1301);
        Check(false, [0x22, 0xd9, 0x28], Active);
        Check(true, [0x22, 0xd9, 0x28], Research);
        Check(false, [0x10, 3], Research, ReadOnlyGuard.Functional);
        Check(false, [0x10, 3], Active);
        Check(true, [0x10, 3], Research with { StationaryInPark = null, ParkingConfirmed = true });
        Check(false, [0x10, 3], Research with { StationaryInPark = false, ParkingConfirmed = true });
        Check(false, [0x3e, 0], default);
        Check(false, [0x24, 0, 1], Active);
        Check(false, [0x22, 0, 2], Active with { Moving = true });
        Check(true, [0x22, 0, 1], Active with { Moving = true });
        Check(false, [0x19, 3], Active with { Moving = true });
        Assert.Throws<GuardViolation>(() => guard.Validate([], false, 0xe80, Active));
    }
}
