using System.Net;
using System.Net.Sockets;

namespace Z001Diag.Protocols;

// Only this type owns socket write calls. Callers never supply a post-validation callback or buffer.
internal static class GuardedSocket
{
    internal static async ValueTask SendAsync(Socket socket, DoipFrame frame, IPEndPoint? destination,
        ReadOnlyGuard guard, ushort tester, OperationContext operation, CancellationToken cancellation)
    {
        byte[] bytes = frame.Encode();
        bool udp = socket.SocketType == SocketType.Dgram;
        guard.Validate(bytes, socket, destination, tester, operation);
        if (udp)
        {
            await socket.SendToAsync(bytes, SocketFlags.None, destination!, cancellation);
            return;
        }
        int sent = 0;
        while (sent < bytes.Length)
        {
            int count = await socket.SendAsync(bytes.AsMemory(sent), SocketFlags.None, cancellation);
            if (count == 0)
                throw new EndOfStreamException();
            sent += count;
        }
    }

    internal static async ValueTask<DoipFrame> ReceiveAsync(Socket socket, CancellationToken cancellation)
    {
        using NetworkStream input = new(socket, ownsSocket: false);
        byte[] header = new byte[DoipFrame.HeaderSize];
        await input.ReadExactlyAsync(header, cancellation);
        byte[] buffer = new byte[header.Length + DoipFrame.PayloadLength(header)];
        header.CopyTo(buffer, 0);
        await input.ReadExactlyAsync(buffer.AsMemory(header.Length), cancellation);
        return DoipFrame.Decode(buffer);
    }
}
