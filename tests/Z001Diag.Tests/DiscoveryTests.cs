using System.Net;
using System.Net.Sockets;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public sealed class DiscoveryTests
{
    private static readonly IPAddress Local = IPAddress.Loopback;
    private static readonly ReadOnlyGuard Guard = new([], _ => { });

    [Fact]
    public async Task SilenceFallsBackToDirectBoundSocket()
    {
        var adapter = SelectedAdapter.Find(Local);
        var discovery = new Discovery(adapter, Guard, 0xe80, TestPorts.Get(39183));
        using var listener = new TcpListener(Local, TestPorts.Get(39183));
        listener.Start();
        int requests = 0;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var announcement = await discovery.IdentifyUdpAsync(Local, (tx, frame, endpoint) =>
        {
            Assert.True(tx);
            Assert.Equal(1, frame.Type);
            Assert.Equal(Local, endpoint.Address);
            requests++;
        }, TestContext.Current.CancellationToken);
        Assert.Null(announcement);
        Assert.Equal(1, requests);
        Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(1950));
        using var socket = await discovery.ConnectTcpAsync([IPAddress.Parse("127.0.0.2"), Local], TestContext.Current.CancellationToken);
        Assert.Equal(Local, ((IPEndPoint)socket.LocalEndPoint!).Address);
        using var peer = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Local, ((IPEndPoint)peer.RemoteEndPoint!).Address);
    }

    [Fact]
    public async Task InterfaceSelectionAndAddressChecksPrecedeNetworkAccess()
    {
        var discovery = new Discovery(new SelectedAdapter(IPAddress.Parse("192.0.2.3"), IPAddress.Parse("255.255.255.0")), Guard, 0xe80, 13400);
        Assert.Equal([IPAddress.Broadcast, IPAddress.Parse("192.0.2.255")], discovery.Destinations(Local));
        Assert.Throws<ArgumentException>(() => SelectedAdapter.Find(IPAddress.Any));
        Assert.Throws<ArgumentException>(() => SelectedAdapter.Find(IPAddress.Parse("192.0.2.3")));
        var local = new Discovery(SelectedAdapter.Find(Local), Guard, 0xe80, 13400);
        Assert.Throws<ArgumentException>(() => local.Destinations(IPAddress.Broadcast));
        await Assert.ThrowsAsync<ArgumentException>(() => local.ConnectTcpAsync([IPAddress.Broadcast], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<IOException>(() => local.ConnectTcpAsync([], TestContext.Current.CancellationToken));
    }
}
