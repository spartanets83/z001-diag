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
        bool started = false;
        async Task ReadExactly(Memory<byte> destination)
        {
            while (!destination.IsEmpty)
            {
                int count;
                try { count = await socket.ReceiveAsync(destination, SocketFlags.None, cancellation); }
                catch (SocketException e) when (started) { throw Truncated(e); }
                if (count == 0 && started) throw Truncated(null);
                started = true;
                if (count == 0) throw new EndOfStreamException();
                destination = destination[count..];
            }
        }
        static EndOfStreamException Truncated(Exception? cause) =>
            new("Incomplete DoIP frame.", cause) { Data = { [typeof(FrameFault)] = FrameFault.Truncated } };

        byte[] header = new byte[DoipFrame.HeaderSize];
        await ReadExactly(header);
        byte[] buffer = new byte[header.Length + DoipFrame.PayloadLength(header)];
        header.CopyTo(buffer, 0);
        await ReadExactly(buffer.AsMemory(header.Length));
        return DoipFrame.Decode(buffer);
    }
}
