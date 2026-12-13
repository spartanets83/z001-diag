using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Simulator;

public sealed class RecordedReplies
{
    private readonly Dictionary<(ushort, string), Queue<List<DiagReply>>> records = [];

    public RecordedReplies(string path)
    {
        foreach (var operation in new TraceFile(path).Records.Where(r => (string?)r["kind"] == "frame" &&
                     (int?)r["op"] > 0 && (string?)r["doip"] is "0x8001" or "0x8003").GroupBy(r => (int)r["op"]!))
        {
            List<DiagReply> replies = [];
            foreach (var row in operation)
            {
                var frame = DoipFrame.Decode(Convert.FromHexString((string)row["wire"]!));
                if ((string?)row["dir"] == "tx")
                {
                    var key = (frame.Target, Convert.ToHexString(frame.Uds));
                    if (!records.TryGetValue(key, out var queue)) records.Add(key, queue = new());
                    queue.Enqueue(replies);
                }
                else replies.Add(frame.Type == 0x8003 ? new(frame.Source, [], frame.Uds[0]) : new(frame.Source, frame.Uds.ToArray()));
            }
        }
    }

    public IReadOnlyList<DiagReply> Next(ushort address, ReadOnlySpan<byte> uds) =>
        records.TryGetValue((address, Convert.ToHexString(uds)), out var queue) && queue.TryDequeue(out var result) ? result : [];
}
