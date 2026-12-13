using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Z001Diag.Protocols;

public interface ISelectedAdapter
{
    IPAddress Address { get; }
    IPAddress Mask { get; }
    void Bind(Socket socket);
}

public sealed record SelectedAdapter(IPAddress Address, IPAddress Mask) : ISelectedAdapter
{
    public static SelectedAdapter Find(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any))
            throw new ArgumentException("Select an IPv4 interface address.");
        var unicast = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(card => card.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(entry => entry.Address.Equals(address))
            ?? throw new ArgumentException("Selected address is not assigned to a network interface.");
        return new(address, unicast.IPv4Mask);
    }

    public void Bind(Socket socket) => socket.Bind(new IPEndPoint(Address, 0));
}

public sealed record GatewayAnnouncement(IPAddress Address, string Vin, ushort LogicalAddress, string Eid, string Gid);

public sealed class Discovery(ISelectedAdapter adapter, ReadOnlyGuard guard, ushort tester, int port)
{
    private bool IsOnSelectedLink(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.Broadcast) || IPAddress.IsLoopback(address) != IPAddress.IsLoopback(adapter.Address))
            return false;
        byte[] remote = address.GetAddressBytes();
        byte[] local = adapter.Address.GetAddressBytes();
        byte[] mask = adapter.Mask.GetAddressBytes();
        return remote[0] < 224 && Enumerable.Range(0, 4).All(i => (remote[i] & mask[i]) == (local[i] & mask[i]));
    }

    internal IEnumerable<IPAddress> Destinations(IPAddress localSimulator)
    {
        if (IPAddress.IsLoopback(adapter.Address))
        {
            if (!IPAddress.IsLoopback(localSimulator))
                throw new ArgumentException("A loopback interface requires a loopback simulator.");
            return [localSimulator];
        }
        byte[] address = adapter.Address.GetAddressBytes();
        byte[] mask = adapter.Mask.GetAddressBytes();
        for (int i = 0; i < address.Length; i++)
            address[i] |= (byte)~mask[i];
        return new[] { IPAddress.Broadcast, new IPAddress(address) }.Distinct();
    }

    public async Task<GatewayAnnouncement?> IdentifyUdpAsync(IPAddress localSimulator,
        Action<bool, DoipFrame, IPEndPoint> trace, CancellationToken cancellation = default)
    {
        var destinations = Destinations(localSimulator);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        adapter.Bind(socket);
        socket.EnableBroadcast = !IPAddress.IsLoopback(adapter.Address);
        var request = new DoipFrame(1, []);
        foreach (var address in destinations)
        {
            var endpoint = new IPEndPoint(address, port);
            await GuardedSocket.SendAsync(socket, request, endpoint, guard, tester, default, cancellation);
            trace(true, request, endpoint);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        byte[] buffer = new byte[65535];
        try
        {
            while (true)
            {
                var response = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None,
                    new IPEndPoint(IPAddress.Any, 0), deadline.Token);
                var peer = (IPEndPoint)response.RemoteEndPoint;
                if (peer.Port != port || !IsOnSelectedLink(peer.Address))
                    continue;
                DoipFrame frame = DoipFrame.Decode(buffer.AsSpan(0, response.ReceivedBytes));
                trace(false, frame, peer);
                if (frame.Type != 4 || frame.Payload.Length is not (32 or 33)) continue;
                return new(peer.Address, Encoding.ASCII.GetString(frame.Payload[..17]),
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(frame.Payload[17..]),
                    Convert.ToHexString(frame.Payload.Slice(19, 6)), Convert.ToHexString(frame.Payload.Slice(25, 6)));
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    internal async Task<Socket> ConnectTcpAsync(IEnumerable<IPAddress> candidates, CancellationToken cancellation)
    {
        var addresses = candidates.Distinct().ToArray();
        if (addresses.Any(a => !IsOnSelectedLink(a)))
            throw new ArgumentException("Gateway address is incompatible with the selected interface.");
        foreach (var address in addresses)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                adapter.Bind(socket);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
                await socket.ConnectAsync(new IPEndPoint(address, port), timeout.Token);
                return socket;
            }
            catch (Exception e) when (e is SocketException || e is OperationCanceledException && !cancellation.IsCancellationRequested)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new IOException("No gateway responded at the configured addresses.");
    }
}
