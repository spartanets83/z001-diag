using System.Net;
using System.Net.Sockets;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public sealed class WireTests
{
    [Fact]
    public void ReadFramesUseNetworkOrderAndValidateLengths()
    {
        var frame = ReadRequest.Identifiers(0x1234, 0xfe10).ToFrame(0xee0, 0x1234);
        Assert.Equal("02FD8001000000090EE01234221234FE10", Convert.ToHexString(frame.Encode()));
        var decoded = DoipFrame.Decode(frame.Encode());
        Assert.Equal(0xee0, decoded.Source);
        Assert.Equal(0x1234, decoded.Target);
        Assert.Equal("221234FE10", Convert.ToHexString(decoded.Uds));
        Assert.Equal("3E80", Convert.ToHexString(ReadRequest.TesterPresent(true).Uds));
        Assert.Equal("1003", Convert.ToHexString(ReadRequest.Session(true).Uds));
        Assert.Equal("1902FF", Convert.ToHexString(ReadRequest.DtcList().Uds));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReadRequest.Identifiers());
        foreach (var bad in new[] { "", "02FD800100100001", "02FD800100000001", "0000000000000000" })
            Assert.Throws<InvalidDataException>(() => DoipFrame.Decode(Convert.FromHexString(bad)));
    }

    [Fact]
    public async Task ReceiverSeesOnlyApprovedFrames()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var token = deadline.Token;
        ReadOnlyGuard guard = new([], _ => { });
        var endpoint = new IPEndPoint(IPAddress.Loopback, TestPorts.Get(39181));
        using var listener = new Socket(SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(endpoint);
        listener.Listen(1);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await client.ConnectAsync(endpoint, token);
        using var receiver = await listener.AcceptAsync(token);
        var request = ReadRequest.DtcList().ToFrame(0xe80, 0x1001);
        var active = new OperationContext(true);
        await Assert.ThrowsAsync<GuardViolation>(async () =>
            await GuardedSocket.SendAsync(client, request, null, guard, 0xe80, default, token));
        await GuardedSocket.SendAsync(client, request, null, guard, 0xe80, active, token);
        Assert.Equal(request.Encode(), (await GuardedSocket.ReceiveAsync(receiver, token)).Encode());
        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using var inbound = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        inbound.Bind(endpoint);
        await GuardedSocket.SendAsync(udp, new(1, []), endpoint, guard, 0xe80, default, token);
        byte[] buffer = new byte[64];
        int size = await inbound.ReceiveAsync(buffer, SocketFlags.None, token);
        Assert.Equal("02FD000100000000", Convert.ToHexString(buffer, 0, size));
    }
}
