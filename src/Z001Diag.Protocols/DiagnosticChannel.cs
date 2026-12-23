using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Z001Diag.Protocols;

public sealed record DiagReply(ushort Source, byte[] Bytes, byte? Nack = null);
public interface IDiagChannel
{
    bool CanProbe(ushort target)=>true;
    Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token);
}

public interface IExchangeLog
{
    void Frame(bool tx, DoipFrame frame, IPEndPoint peer, bool udp);
    void Late(DoipFrame frame, IPEndPoint peer) => Frame(false, frame, peer, false);
    void Unsupported(ushort target,ushort[] dids) { }
    void Ambiguous(ushort target, ushort[] dids, byte nrc) { }
    void Operation(bool opened);
    void Operation(bool opened, OperationContext state) => Operation(opened);
}

public sealed class RoutingRefused(byte code) : IOException($"Routing activation 0x{code:X2}: {Describe(code)}")
{
    public byte Code => code;
    private static string Describe(byte code) => code switch
    {
        0 => "unknown tester address",
        1 => "all connections occupied",
        2 => "different source on this connection",
        3 => "tester already connected",
        4 => "authentication required",
        5 => "confirmation rejected",
        6 => "unsupported activation type",
        7 => "secure connection required",
        0x11 => "confirmation pending",
        _ => "gateway refused activation"
    };
}

public sealed class DiagnosticChannel : IDiagChannel, IAsyncDisposable
{
    private readonly Socket socket;
    private readonly IPEndPoint peer;
    private readonly ReadOnlyGuard guard;
    private readonly ushort tester;
    private readonly IExchangeLog log;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<DoipFrame> inbox = Channel.CreateBounded<DoipFrame>(256);
    private readonly RequestQueue operation = new();
    private readonly SemaphoreSlim writer = new(1);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly RequestLoad load = new(minimumGapUs: 36_000);
    private readonly Task receiver;
    private int disposed;
    private readonly OperationContext context;
    public Func<ushort,ushort,bool>? StationaryRead { private get; set; }
    public Func<bool>? Moving { private get; set; }
    public IPAddress Address => peer.Address;
    public ushort Gateway { get; private set; }

    private DiagnosticChannel(Socket socket, ushort tester, ReadOnlyGuard guard, IExchangeLog log, OperationContext context)
    {
        this.socket = socket;
        this.tester = tester;
        this.guard = guard;
        this.log = log;
        this.context = context;
        peer = (IPEndPoint)socket.RemoteEndPoint!;
        receiver = ReceiveAsync();
    }

    public static async Task<DiagnosticChannel> OpenAsync(Discovery discovery, IEnumerable<IPAddress> candidates,
        ushort tester, ReadOnlyGuard guard, IExchangeLog log, OperationContext context, CancellationToken token)
    {
        var channel = new DiagnosticChannel(await discovery.ConnectTcpAsync(candidates, token), tester, guard, log, context);
        try
        {
            byte[] activation = new byte[7];
            BinaryPrimitives.WriteUInt16BigEndian(activation, tester);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await channel.SendAsync(new(5, activation), default, timeout.Token);
            var reply = await channel.Next(timeout.Token);
            if (reply.Type != 6 || reply.Payload.Length is not (9 or 13) || reply.Source != tester)
                throw new InvalidDataException("Invalid routing activation response.");
            if (reply.Payload[4] != 0x10) throw new RoutingRefused(reply.Payload[4]);
            channel.Gateway = reply.Target;
            return channel;
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }

    private sealed record Expired(ushort Target, ReadRequest Request, long Until, TaskCompletionSource Received);
    private readonly List<Expired> expired = [];
    private ushort? readingDid;
    private bool finalNrcQueued;
    public Action<ushort, ushort[], byte>? Ambiguous { get; set; }

    private readonly HashSet<ushort> uncertain=[];
    public bool CanProbe(ushort target) { lock(expired)return !uncertain.Contains(target); }
    private void Uncertain(ushort target)
    {
        if(target!=ReadOnlyGuard.Functional)lock(expired)uncertain.Add(target);
    }

    private void Remember(ushort target, ReadRequest request)
    {
        if (target == ReadOnlyGuard.Functional) return;
        Uncertain(target);
        lock (expired)
            expired.Add(new(target, request, clock.ElapsedMilliseconds + 5000,
                new(TaskCreationOptions.RunContinuationsAsynchronously)));
    }

    private static bool SingleDid(ReadRequest r) => r.Uds is [0x22, _, _];
    private async Task WaitForLate(ushort target, ReadRequest request, bool retry, CancellationToken token)
    {
        Expired[] conflicts;
        lock (expired)
        {
            expired.RemoveAll(x => x.Until <= clock.ElapsedMilliseconds);
            conflicts = expired.Where(x => (target == ReadOnlyGuard.Functional || x.Target == target)
                && x.Request.Uds[0] == request.Uds[0] && (retry || target == ReadOnlyGuard.Functional ||
                !SingleDid(request) || !SingleDid(x.Request) || x.Request.Uds.SequenceEqual(request.Uds))).ToArray();
        }
        foreach (var item in conflicts)
        {
            long remaining = item.Until - clock.ElapsedMilliseconds;
            if (remaining <= 0) continue;
            try { await item.Received.Task.WaitAsync(TimeSpan.FromMilliseconds(remaining), token); }
            catch (TimeoutException) { }
        }
        lock (expired)
        {
            while (inbox.Reader.TryRead(out var stale))
                if(stale.Type==0x8001)Uncertain(stale.Source);
            finalNrcQueued = false;
            if (SingleDid(request)) readingDid = target;
        }
    }

    private bool Late(DoipFrame frame, out bool queuedLate)
    {
        queuedLate = false;
        if (frame.Type != 0x8001 || frame.Payload.Length < 5 || frame.Target != tester ||
            frame.Payload.Length < 6 && frame.Uds[0] != 0x54) return false;
        bool negative = frame.Uds[0] == 0x7f;
        lock (expired)
        {
            // Before an NRC, an expired DID echo is unambiguously late.
            // After it, preserve receive order until the operation resolves both replies.
            if (readingDid == frame.Source)
            {
                if (frame.Uds is [0x7f, 0x22, var code])
                {
                    if (code != 0x78)
                    {
                        queuedLate = finalNrcQueued;
                        finalNrcQueued = true;
                    }
                    return false;
                }
                if (finalNrcQueued && frame.Uds[0] == 0x62)
                {
                    queuedLate = true;
                    return false;
                }
            }
            var item = expired.FirstOrDefault(x => x.Target == frame.Source && x.Until > clock.ElapsedMilliseconds &&
                (negative ? x.Request.Uds[0] == frame.Uds[1] : Matches(x.Request.Uds, frame.Uds)));
            if (item == null) return false;
            Uncertain(frame.Source);
            log.Late(frame, peer);
            if (!negative || frame.Uds is [0x7f, _, not 0x78])
            {
                expired.Remove(item);
                item.Received.TrySetResult();
            }
            return true;
        }
    }

    private async Task<bool> Overlap(ushort target, ReadRequest request, byte nrc, CancellationToken token)
    {
        if (!SingleDid(request)) return false;
        ushort[] dids;
        lock (expired)
        {
            dids = expired.Where(x => x.Target == target && SingleDid(x.Request) && x.Until > clock.ElapsedMilliseconds)
                .Select(x => BinaryPrimitives.ReadUInt16BigEndian(x.Request.Uds[1..])).ToArray();
            if (dids.Length == 0) return false;
            Remember(target,request);
        }
        ushort[] affected = [..dids,BinaryPrimitives.ReadUInt16BigEndian(request.Uds[1..])];
        log.Ambiguous(target, affected, nrc);
        Ambiguous?.Invoke(target,affected,nrc);
        // The first NRC already accounts for one request. Keep all possible
        // echoes until the remaining replies arrive, including queued frames.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var candidates = affected.ToHashSet();
        try
        {
            for (int remaining = dids.Length; remaining > 0;)
            {
                var frame = await Next(limit.Token);
                if (frame.Type != 0x8001 || frame.Source != target || frame.Target != tester) continue;
                if (frame.Uds is [0x7f, 0x22, not 0x78] ||
                    frame.Uds is [0x62, _, _, ..] && candidates.Remove(BinaryPrimitives.ReadUInt16BigEndian(frame.Uds[1..])))
                    remaining--;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested) { }
        lock (expired)
        {
            expired.RemoveAll(x => x.Target == target && SingleDid(x.Request));
            readingDid = null;
        }
        return true;
    }

    private async ValueTask<DoipFrame> Next(CancellationToken token)
    {
        try { return await inbox.Reader.ReadAsync(token); }
        catch (ChannelClosedException e) when (e.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    private async Task ReceiveAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var frame = await GuardedSocket.ReceiveAsync(socket, lifetime.Token);
                if ((frame.Type is 0x8001 or 0x8002 or 0x8003 && frame.Payload.Length < 5) ||
                    (frame.Type == 7 && !frame.Payload.IsEmpty))
                    throw new InvalidDataException("Malformed DoIP response.");
                if (Late(frame, out bool queuedLate)) continue;
                if (queuedLate) { Uncertain(frame.Source); log.Late(frame, peer); }
                else log.Frame(false, frame, peer, false);
                if (frame.Type == 7 && frame.Payload.IsEmpty)
                {
                    byte[] address = new byte[2];
                    BinaryPrimitives.WriteUInt16BigEndian(address, tester);
                    await SendAsync(new(8, address), default, lifetime.Token);
                }
                else if (frame.Type != 0x8002)
                    await inbox.Writer.WriteAsync(frame, lifetime.Token);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            inbox.Writer.TryComplete(error);
        }
        finally { inbox.Writer.TryComplete(); }
    }

    private async Task SendAsync(DoipFrame frame, OperationContext state, CancellationToken token)
    {
        await writer.WaitAsync(token);
        try
        {
            if (frame.Type == 0x8001 && !state.Moving && Moving?.Invoke() == true) throw new GuardViolation("Moving");
            if (frame.Type==0x8001 && state.Moving && frame.Uds[0]==0x22 && StationaryRead is {} eligible)
                for (int offset=1;offset<frame.Uds.Length;offset+=2)
                    if (!eligible(frame.Target,BinaryPrimitives.ReadUInt16BigEndian(frame.Uds[offset..])))
                        throw new GuardViolation("Moving");
            await GuardedSocket.SendAsync(socket, frame, null, guard, tester, state, token);
            log.Frame(true, frame, peer, false);
        }
        finally { writer.Release(); }
    }

    public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token) =>
        ReadAsync(target, request, RequestPriority.User, token);

    public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, RequestPriority priority, CancellationToken token) =>
        ExecuteAsync(target, request, priority, context, token);

    // Stage 7: behind the gateway long answers take longer than P2. On the 2024 001 a 0x19 0x0A list of 0.5–0.7 kB
    // arrived after 1.05–1.71 s and a 0x22 array of 0.4 kB after 0.68 s, both without 0x78.
    // rc.10: a module erases its fault memory before it answers 0x14, so the wait is longer and each 0x78 renews it.
    public const int DtcTimeoutMs = 3000, ResearchTimeoutMs = 2500, ClearTimeoutMs = 5000;
    internal static int ResponseTimeout(ReadRequest request, bool research, int requested) =>
        request.Uds[0] == 0x14 ? ClearTimeoutMs : request.Uds[0] == 0x19 ? DtcTimeoutMs : research ? Math.Clamp(requested, 250, ResearchTimeoutMs) : 1000;

    public async Task<IReadOnlyList<DiagReply>> ExecuteAsync(ushort target, ReadRequest request, RequestPriority priority,
        OperationContext state, CancellationToken token, int timeoutMs=1000)
    {
        await operation.EnterAsync(priority, token);
        bool sent = false;
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            bool retry = false;
            while (true)
            {
                var current = state with { Moving = state.Moving || Moving?.Invoke() == true };
                log.Operation(true, current);
                var dids = request.Uds[0] == 0x22 ? Enumerable.Range(0, request.Uds.Length / 2)
                    .Select(i => BinaryPrimitives.ReadUInt16BigEndian(request.Uds[(1 + 2 * i)..])).ToArray() : [];
                long now() => clock.Elapsed.Ticks / 10;
                long wait;
                await WaitForLate(target, request, retry, token);
                while ((wait = load.RequiredDelayUs(now(), current.Moving, dids)) > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(wait / 1000d)) + (current.Moving ? 20 : 0)), token);
                if (!current.Moving && Moving?.Invoke() == true) throw new GuardViolation("Moving");
                if (inbox.Reader.Completion.IsCompleted) await inbox.Reader.Completion;
                sent = true;
                await SendAsync(request.ToFrame(tester, target), current with { Active = true }, token);
                load.Record(now(), current.Moving, dids);
                List<DiagReply> replies = [];
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(ResponseTimeout(request, state.Research, timeoutMs)));
                int pending = 0;
                bool pendingBudgetStarted = false;
                while (true)
                {
                    DoipFrame frame;
                    try { frame = await Next(timeout.Token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
                    {
                        if (pending > 0) throw new InvalidDataException("Pending response deadline exceeded.");
                        Remember(target, request);
                        return replies;
                    }
                    if (frame.Type is not (0x8001 or 0x8003) || frame.Payload.Length < 5 ||
                        frame.Target != tester || (target != ReadOnlyGuard.Functional && frame.Source != target &&
                        !(frame.Type == 0x8003 && frame.Source == Gateway))) continue;
                    if (frame.Type == 0x8003) return [new(frame.Source, [], frame.Uds[0])];
                    if (frame.Uds[0] == 0x7f)
                    {
                        if (frame.Uds.Length != 3 || frame.Uds[1] != request.Uds[0]) continue;
                        if (frame.Uds[2] == 0x78)
                        {
                            if (++pending > 8) throw new InvalidDataException("Too many pending responses.");
                            if (!pendingBudgetStarted || request.Uds[0] == 0x14)
                            {
                                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                                pendingBudgetStarted = true;
                            }
                            continue;
                        }
                        if (!retry && await Overlap(target,request,frame.Uds[2],token))
                        {
                            log.Operation(false);
                            Uncertain(target);
                            retry = true;
                            sent = false;
                            break;
                        }
                    }
                    else if (!Matches(request.Uds, frame.Uds))
                    {
                        Uncertain(frame.Source);
                        continue;
                    }
                    pending = 0;
                    replies.Add(new(frame.Source, frame.Uds.ToArray()));
                    if (target != ReadOnlyGuard.Functional) return replies;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (sent) Remember(target, request);
            throw;
        }
        catch (GuardViolation) { throw; }
        catch
        {
            if (sent) { Uncertain(target); Abort(); }
            throw;
        }
        finally
        {
            lock (expired) readingDid = null;
            try { log.Operation(false); }
            finally { operation.Leave(); }
        }
    }

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response)
    {
        // A multi-DID response can start at any supported member.
        if(request[0]==0x22 && request.Length>3 && response is [0x62,_,_,..])
        {
            for(int i=1;i+1<request.Length;i+=2)
                if(request.Slice(i,2).SequenceEqual(response.Slice(1,2)))return true;
            return false;
        }
        if (request[0] == 0x14) return response is [0x54];
        int echo = request[0] is 0x22 or 0x24 ? 2 : 1;
        if (request[0] == 0x24 && (request.Length != 3 || response.Length < 4)) return false;
        return response.Length > echo && response[0] == request[0] + 0x40 &&
            response.Slice(1, echo).SequenceEqual(request.Slice(1, echo));
    }

    private void Abort() { lifetime.Cancel(); socket.Dispose(); }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Abort();
        await receiver;
        lifetime.Dispose();
    }
}
