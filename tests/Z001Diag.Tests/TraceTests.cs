using System.Net;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class TraceTests
{
    [Fact]
    public async Task AuditReplayAndExportUseActualFrameBytes()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var peer = new IPEndPoint(IPAddress.Loopback, 13400);
            var request = ReadRequest.Identifiers(1);
            using (var log = new TraceWriter(path, IPAddress.Loopback, peer.Address, 0xe80, "test"))
            {
                log.Frame(true, new(1, []), peer, true);
                log.Operation(true);
                log.Frame(true, request.ToFrame(0xe80, 0x1001), peer, false);
                log.Frame(false, DoipFrame.Addressed(0x8001, 0x1001, 0xe80, [0x62, 0, 1, 1]), peer, false);
                log.Operation(false);
                log.Reject("test rejection");
            }
            var trace = new TraceFile(path);
            Assert.Empty(trace.Audit([]));
            var reply = Assert.Single(await new ReplayChannel(trace).ReadAsync(0x1001, request, TestContext.Current.CancellationToken));
            Assert.Equal("62000101", Convert.ToHexString(reply.Bytes));
            using MemoryStream capture = new();
            PcapExport.Write(trace, capture);
            Assert.StartsWith("0A0D0D0A", Convert.ToHexString(capture.ToArray()));
            var row = trace.Records[2];
            string forbidden = "02FD8001000000060E8010011400";
            row["wire"] = forbidden; row["uds"] = "1400";
            Assert.Single(trace.Audit([]));
        }
        finally { File.Delete(path); }
    }
}
