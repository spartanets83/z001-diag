using System.Net;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class TraceViolationTests
{
    [Fact]
    public void AuditorFindsPolicyViolationsUsingRecordedBytesAndTimes()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        IPEndPoint peer = new(IPAddress.Loopback, 13400);
        try
        {
            using (var log = new TraceWriter(path, peer.Address, peer.Address, 0xe80, "negative-fixture"))
            {
                log.Operation(true);
                log.Frame(true, ReadRequest.Session(true).ToFrame(0xe80, ReadOnlyGuard.Functional), peer, false);
                log.Frame(true, ReadRequest.Identifiers(0xee13).ToFrame(0xe80, ReadOnlyGuard.Functional), peer, false);
                log.Frame(true, ReadRequest.Identifiers(1).ToFrame(0xe80, 0x1001), peer, false);
                log.Frame(true, ReadRequest.Identifiers(1).ToFrame(0xe80, 0x1001), peer, false);
                log.Operation(false);
                log.Frame(true, ReadRequest.TesterPresent().ToFrame(0xe80, 0x1001), peer, false);
            }
            var trace = new TraceFile(path);
            long i = 0;
            foreach (var row in trace.Records) row["mono_us"] = ++i;
            var errors = trace.Audit([]);
            Assert.Equal(4, errors.Count);
            Assert.Contains(errors, e => e.Contains("SAFE-05", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }
}
