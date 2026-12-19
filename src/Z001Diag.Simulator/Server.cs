using System.Net;
using System.Net.Sockets;
using System.Text;
using Z001Diag.Protocols;

namespace Z001Diag.Simulator;

public sealed record Scenario(bool Announce = false, byte Activation = 0x10, bool AnswerFirst = false, int Pending = 0,
    int DelayMin = 20, int DelayMax = 80, byte? Nrc = null, bool Drop = false, int LateAt = 0, int LateEvery = 0, int DisconnectAt = 0, bool LowVoltage = false, string? Software = null, bool Changed = false, bool Stress = false);

public sealed class Server
{
    private readonly IPEndPoint endpoint;
    private Vehicle model;
    private Scenario scenario;
    private Socket? active;
    private int requests, activations;
    public RecordedReplies? Recording { get; init; }
    public CarReplay? Replay { get; init; }
    public Action<ushort,byte[],byte[]>? Truth { get; set; }
    public Func<byte[],bool>? DelayOnce { get; set; }
    public Action<ushort,byte[]>? Received { get; set; }
    public int Activations => Volatile.Read(ref activations);
    public Server(IPEndPoint endpoint, Vehicle model, Scenario scenario)
    {
        if (!IPAddress.IsLoopback(endpoint.Address)) throw new ArgumentException("Simulator requires loopback.");
        if (endpoint.Port != 13400 && (!endpoint.Address.Equals(IPAddress.Loopback) || endpoint.Port is < 39100 or > 39199))
            throw new ArgumentException("Use simulator port 13400 or 127.0.0.1 ports 39100–39199.");
        Validate(scenario);
        this.endpoint = endpoint; this.model = model; this.scenario = scenario;
    }
    public void Load(Vehicle vehicle) => Volatile.Write(ref model, vehicle);
    public void Configure(Scenario value) { Validate(value); Volatile.Write(ref scenario, value); }
    private static void Validate(Scenario value)
    {
        if (value.LateAt < 0 || value.LateEvery < 0 || value.DelayMin < 0 || value.DelayMax < value.DelayMin || value.DelayMax > 60_000 || value.Pending is < 0 or > 32)
            throw new ArgumentException("Invalid simulator delay or pending count.");
    }
    public void Disconnect() => Volatile.Read(ref active)?.Dispose();

    public int Port=>endpoint.Port;
    public Task RunAsync(CancellationToken token)
    {
        var bound=LoopbackListeners.Bind(endpoint);
        endpoint.Port=bound.Endpoint.Port;
        return RunBound(bound,token);
    }

    private async Task RunBound(LoopbackListeners bound,CancellationToken token)
    {
        using var sockets=bound;
        var tcp=bound.Tcp;
        var udp=bound.Udp;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var announcements = Announce(udp, lifetime.Token);
        List<Task> clients = [];
        try
        {
            while (true)
            {
                var socket = await tcp.AcceptAsync(token);
                socket.NoDelay = true;
                clients.RemoveAll(t => t.IsCompletedSuccessfully);
                clients.Add(Serve(socket, lifetime.Token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(clients.Append(announcements));
        }
    }

    private static ValueTask Send(Socket socket, DoipFrame frame, CancellationToken token, IPEndPoint? peer = null) =>
        GuardedSocket.SendAsync(socket, frame, peer, ReadOnlyGuard.SimulatorResponses, 0, default, token);

    private async Task Announce(Socket socket, CancellationToken token)
    {
        byte[] buffer = new byte[128];
        try
        {
            while (true)
            {
                var packet = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token);
                if (!Volatile.Read(ref scenario).Announce) continue;
                DoipFrame request;
                try { request = DoipFrame.Decode(buffer.AsSpan(0, packet.ReceivedBytes)); }
                catch (InvalidDataException) { continue; }
                if (request.Type != 1 || !request.Payload.IsEmpty) continue;
                var car = Volatile.Read(ref model);
                byte[] payload = [..Encoding.ASCII.GetBytes(car.Vin),(byte)(car.Gateway>>8),(byte)car.Gateway,
                    2,0,0,0,0,1,2,0,0,0,0,2,0];
                await Send(socket, new(4, payload), token, (IPEndPoint)packet.RemoteEndPoint);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task Serve(Socket socket, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var gate = new SemaphoreSlim(1);
        List<Task> delayed = [];
        async Task Reply(DoipFrame message, bool late = false)
        {
            if (late) await Task.Delay(1500, lifetime.Token);
            await gate.WaitAsync(lifetime.Token);
            try { await Send(socket, message, lifetime.Token); }
            finally { gate.Release(); }
        }
        using (socket)
            try
            {
                var activation = await GuardedSocket.ReceiveAsync(socket, token);
                if (activation.Type != 5 || activation.Payload.Length != 7) return;
                ushort tester = activation.Source;
                var car = Volatile.Read(ref model);
                byte code = Volatile.Read(ref scenario).Activation;
                if (tester is < 0xe00 or > 0xfff) code = 0;
                if (code == 0x10 && Interlocked.CompareExchange(ref active, socket, null) != null) code = 1;
                await Send(socket, new(6, [(byte)(tester >> 8), (byte)tester, (byte)(car.Gateway >> 8), (byte)car.Gateway, code, 0, 0, 0, 0]), token);
                if (code != 0x10) return;
                Interlocked.Increment(ref activations);
                await Send(socket, new(7, []), token);
                while (true)
                {
                    var frame = await GuardedSocket.ReceiveAsync(socket, token);
                    if (frame.Type == 8) continue;
                    if (frame.Type != 0x8001 || frame.Payload.Length < 6 || frame.Source != tester) return;
                    var settings = Volatile.Read(ref scenario);
                    Received?.Invoke(frame.Target, frame.Uds.ToArray());
                    int index = Interlocked.Increment(ref requests);
                    if (index == settings.DisconnectAt) return;
                    bool late = DelayOnce?.Invoke(frame.Uds.ToArray())==true || index == settings.LateAt || settings.LateEvery > 0 && index % settings.LateEvery == 0;
                    await Task.Delay(Random.Shared.Next(settings.DelayMin, settings.DelayMax + 1), token);
                    if (settings.Drop) continue;
                    var vehicle = Volatile.Read(ref model);
                    vehicle.LowVoltage = settings.LowVoltage;
                    vehicle.Software = settings.Software;
                    vehicle.Changed = settings.Changed; vehicle.Stress = settings.Stress;
                    var replies = Recording?.Next(frame.Target, frame.Uds) ?? Replay?.Next(frame.Target, frame.Uds) ?? vehicle.Respond(frame.Target, frame.Uds.ToArray());
                    var ack = DoipFrame.Addressed(0x8002, frame.Target, tester, [0]);
                    if (!settings.AnswerFirst && !replies.Any(r => r.Nack != null)) await Reply(ack);
                    foreach (var reply in replies)
                    {
                        Truth?.Invoke(reply.Source,frame.Uds.ToArray(),reply.Bytes);
                        if (reply.Nack is byte nack)
                        { await Reply(DoipFrame.Addressed(0x8003, reply.Source, tester, [nack])); continue; }
                        for (int i = 0; i < Math.Max(settings.Pending,vehicle.Pending(frame.Target,frame.Uds)?1:0); i++)
                            await Reply(DoipFrame.Addressed(0x8001, reply.Source, tester, [0x7f, frame.Uds[0], 0x78]));
                        byte[] bytes = settings.Nrc is byte nrc ? [0x7f, frame.Uds[0], nrc] : reply.Bytes;
                        var send = Reply(DoipFrame.Addressed(0x8001, reply.Source, tester, bytes), late);
                        if (!late) await send;
                        else { delayed.RemoveAll(t => t.IsCompletedSuccessfully); delayed.Add(send); }
                    }
                    if (settings.AnswerFirst && !replies.Any(r => r.Nack != null)) await Reply(ack);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException or GuardViolation) { }
            finally
            {
                Interlocked.CompareExchange(ref active, null, socket);
                lifetime.Cancel();
                try { await Task.WhenAll(delayed); }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException or IOException) { }
            }
    }
}
