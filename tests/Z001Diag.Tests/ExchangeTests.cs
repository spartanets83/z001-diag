using System.Net;
using System.Net.Sockets;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class ExchangeTests : IExchangeLog
{
    [Theory]
    [InlineData(false, "62010202")]
    [InlineData(true, "62010202")]
    [InlineData(true, "62010101")]
    [InlineData(true, "7F2231")]
    public async Task DifferentDidAfterTimeout(bool negative, string remaining)
    {
        var token = TestContext.Current.CancellationToken;
        await Run(async s =>
        {
            await Read(s,5);
            await Send(s,Activated(16));
            await Read(s,0x8001);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await Read(s,0x8001);
            Assert.InRange(timer.ElapsedMilliseconds,900,1450);
            await Task.Delay(1500-(int)timer.ElapsedMilliseconds,token);
            await Send(s,DoipFrame.Addressed(0x8001,0x1001,0xe80,negative ? [0x7f,0x22,0x31] : [0x62,1,1,1]));
            if (negative)
            {
                await Send(s,DoipFrame.Addressed(0x8001,0x1001,0xe80,[0x7f,0x22,0x78]));
                await Send(s,DoipFrame.Addressed(0x8001,0x1001,0xe80,[0x62,1,3,7]));
            }
            await Send(s,DoipFrame.Addressed(0x8001,0x1001,0xe80,Convert.FromHexString(remaining)));
            if (negative)
            {
                timer.Restart();
                await Read(s,0x8001);
                Assert.True(timer.Elapsed < TimeSpan.FromSeconds(4));
                await Send(s,DoipFrame.Addressed(0x8001,0x1001,0xe80,[0x62,1,2,3]));
            }
        },async opening =>
        {
            await using var channel = await opening;
            ushort[] ambiguous = [];
            channel.Ambiguous = (_,dids,_)=>ambiguous=dids;
            Assert.Empty(await channel.ReadAsync(0x1001,ReadRequest.Identifiers(0x101),token));
            var result = Assert.Single(await channel.ReadAsync(0x1001,ReadRequest.Identifiers(0x102),token));
            Assert.Equal(negative ? 3 : 2,result.Bytes[^1]);
            Assert.Equal<ushort>(negative ? [0x101,0x102] : [],ambiguous);
            Assert.Equal(negative ? 6 : 4,operations.Count);
        });
    }

    private readonly List<bool> operations = [];
    private TraceWriter? trace;
    void IExchangeLog.Frame(bool tx, DoipFrame frame, IPEndPoint peer, bool udp) => trace!.Frame(tx, frame, peer, udp);
    void IExchangeLog.Operation(bool opened) { operations.Add(opened); trace!.Operation(opened); }
    private static readonly IPAddress Local = IPAddress.Loopback;
    private static readonly ReadOnlyGuard Guard = new([], _ => { });

    private async Task Run(Func<Socket, Task> gateway, Func<Task<DiagnosticChannel>, Task> test)
    {
        using var listener = new TcpListener(Local, TestPorts.Get(39184));
        listener.Start();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") ?? Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        using var recording = new TraceWriter(path, Local, Local, 0xe80, "exchange-test");
        trace = recording;
        var opening = DiagnosticChannel.OpenAsync(new(SelectedAdapter.Find(Local), Guard, 0xe80, TestPorts.Get(39184)),
            [Local], 0xe80, Guard, this, new(true), token);
        using var peer = await listener.AcceptSocketAsync(token);
        await Task.WhenAll(gateway(peer), test(opening)).WaitAsync(TimeSpan.FromSeconds(8), token);
    }

    private static async Task Send(Socket peer, DoipFrame frame)
    {
        using NetworkStream output = new(peer, false);
        await output.WriteAsync(frame.Encode(), TestContext.Current.CancellationToken);
    }
    private static async Task Read(Socket peer, int type)
    {
        var frame = await GuardedSocket.ReceiveAsync(peer, TestContext.Current.CancellationToken);
        Assert.Equal(type, frame.Type);
    }
    private static DoipFrame Activated(byte code) => new(6, [0x0e, 0x80, 0x10, 1, code, 0, 0, 0, 0]);

    [Fact]
    public async Task ActivationDenialsRetainGatewayCode()
    {
        foreach (byte code in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 0x11, 0xfe })
            await Run(async s => { await Read(s, 5); await Send(s, Activated(code)); }, async opening =>
            {
                var error = await Assert.ThrowsAsync<RoutingRefused>(() => opening);
                Assert.Equal(code, error.Code);
            });
    }

    [Fact]
    public async Task LateAckAlivePendingNackAndNrc()
    {
        await Run(async s =>
        {
            await Read(s, 5);
            await Send(s, new(7, []));
            await Read(s, 8);
            await Send(s, Activated(0x10));
            await Read(s, 0x8001);
            await Send(s, DoipFrame.Addressed(0x8001, 0x1001, 0xe80, [0x7f, 0x22, 0x78]));
            await Send(s, DoipFrame.Addressed(0x8001, 0x1001, 0xe80, [0x62, 0x12, 0x34, 9]));
            await Send(s, DoipFrame.Addressed(0x8002, 0x1001, 0xe80, [0]));
            await Read(s, 0x8001);
            await Send(s, DoipFrame.Addressed(0x8003, 0x1001, 0xe80, [3]));
            await Read(s, 0x8001);
            await Send(s, DoipFrame.Addressed(0x8001, 0x1001, 0xe80, [0x7f, 0x22, 0x31]));
        }, async opening =>
        {
            await using var channel = await opening;
            Assert.Equal(0x1001, channel.Gateway);
            var request = ReadRequest.Identifiers(0x1234);
            var token = TestContext.Current.CancellationToken;
            Assert.Equal("62123409", Convert.ToHexString(Assert.Single(await channel.ReadAsync(0x1001, request, token)).Bytes));
            Assert.Equal<byte?>(3, Assert.Single(await channel.ReadAsync(0x1ffe, request, token)).Nack);
            Assert.Equal("7F2231", Convert.ToHexString(Assert.Single(await channel.ReadAsync(0x1001, request, token)).Bytes));
            Assert.Equal([true, false, true, false, true, false], operations);
        });
    }

    [Fact]
    public async Task PendingLimitAndTimeout()
    {
        foreach (int pending in new[] { 0, 9 })
            await Run(async s =>
            {
                await Read(s, 5);
                await Send(s, Activated(0x10));
                await Read(s, 0x8001);
                for (int i = 0; i < pending; i++)
                    await Send(s, DoipFrame.Addressed(0x8001, 0x1001, 0xe80, [0x7f, 0x19, 0x78]));
            }, async opening =>
            {
                await using var channel = await opening;
                var read = channel.ReadAsync(0x1001, ReadRequest.DtcList(), TestContext.Current.CancellationToken);
                if (pending == 0) Assert.Empty(await read);
                else await Assert.ThrowsAsync<InvalidDataException>(() => read);
            });
    }
}
