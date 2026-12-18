using System.Buffers.Binary;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public sealed class GuardTests
{
    private static readonly OperationContext Active = new(true);
    private static readonly OperationContext Research = new(true, true, true, true, true);
    private readonly List<string> failures = [];
    private ReadOnlyGuard Guard => new([new(0x1601, 0xd928, HazardAction.Caution)], failures.Add, [(0x1601, 1)]);

    [Fact]
    public void SimulatorPositiveResponseAllowlist()
    {
        using var pair=Z001Diag.Simulator.LoopbackListeners.Bind(new(System.Net.IPAddress.Loopback,39196));
        var socket=pair.Tcp;
        var endpoint=pair.Endpoint;
        for (byte sid = 0x40; sid <= 0x7e; ++sid)
        {
            var frame = Frame(0x8001, [0x10, 1, 0x0e, 0x80, sid, 0xdd, 1, 3]);
            void Validate() => ReadOnlyGuard.SimulatorResponses.Validate(frame, socket, endpoint, 0xe80, Research);
            if (sid is 0x50 or 0x59 or 0x62 or 0x64 or 0x7e) Validate();
            else Assert.Throws<GuardViolation>(Validate);
        }
    }

    [Theory]
    [InlineData("zeekr001-2024")]
    [InlineData("zeekr001-2021")]
    [InlineData("polestar4-reference")]
    public void ScalingRequiresModelAndExactEcho(string model)
    {
        var car = new Simulator.Vehicle(new Core.Catalog(), model);
        var request = ReadRequest.Scaling(0xdd01);
        byte[] response = Assert.Single(car.Respond(0x1001, request.Uds.ToArray())).Bytes;
        Assert.Equal(new byte[] { 0x64, 0xdd, 1, 3 }, response);
        Assert.True(DiagnosticChannel.Matches(request.Uds, response));
        Assert.False(DiagnosticChannel.Matches(ReadRequest.Scaling(0xdd02).Uds, response));
        Assert.False(DiagnosticChannel.Matches(ReadRequest.Identifiers(0xdd01).Uds, response));
        Assert.False(DiagnosticChannel.Matches(request.Uds, response[..3]));
        Assert.Equal(new byte[] { 0x7f, 0x24, 0x31 }, Assert.Single(car.Respond(0x1001, [0x24, 0xdd, 2])).Bytes);
    }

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
        Check(false, [0x22, 0xee, 0x13], Active, 0x1301);
        Check(false, [0x22, 0xdd, 1, 0xee, 0x13], Active, 0x1301);
        Check(false, [0x22, 0xee, 0x14, 0xdd, 1], Active, 0x1301);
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
