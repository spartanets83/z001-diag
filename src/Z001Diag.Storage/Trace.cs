using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Storage;

public sealed class TraceWriter : IExchangeLog, IDisposable
{
    private readonly StreamWriter file;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object sync = new();
    private int operation;
    private bool active;

    public TraceWriter(string path, IPAddress local, IPAddress gateway, ushort tester, string profile, bool demo = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        Write(new
        {
            v = 1,
            kind = "session",
            version = "0.6.0-rc.1",
            data_version = "1",
            profile, demo,
            adapter = local.ToString(),
            gateway = gateway.ToString(),
            tester,
            t = DateTime.UtcNow
        });
    }
    private void Write(object value) => file.WriteLine(JsonSerializer.Serialize(value));
    public void Operation(bool opened) => Operation(opened, default);
    public void Operation(bool opened, OperationContext state)
    {
        lock (sync)
        {
            if (opened) operation++;
            active = opened;
            Write(new { v = 1, kind = opened ? "begin" : "end", op = operation, state, t = DateTime.UtcNow, mono_us = clock.Elapsed.Ticks / 10 });
        }
    }
    public void Unsupported(ushort target,ushort[] dids)
    {
        lock(sync)Write(new {v=1,kind="unsupported",op=operation,t=DateTime.UtcNow,
            mono_us=clock.Elapsed.Ticks/10,target,dids});
    }
    public void Ambiguous(ushort target, ushort[] dids, byte nrc)
    {
        lock (sync) Write(new { v = 1, kind = "ambiguous", op = operation, t = DateTime.UtcNow,
            mono_us = clock.Elapsed.Ticks / 10, target, dids, nrc });
    }
    public void Multimedia(string template,int exit,int size,string hash)
    {
        if(!TraceFile.Template(template))throw new InvalidDataException("ADB");
        lock(sync)Write(new {v=1,kind="adb",ch="adb",dir="rx",op=0,t=DateTime.UtcNow,mono_us=clock.Elapsed.Ticks/10,template,exit,size,hash});
    }
    public void Reject(string reason)
    {
        lock (sync) Write(new { v = 1, kind = "rejected", op = operation, t = DateTime.UtcNow, mono_us = clock.Elapsed.Ticks / 10, note = reason });
    }
    public void Late(DoipFrame frame, IPEndPoint peer) => Record(false, frame, peer, false, true);
    public void Frame(bool tx, DoipFrame frame, IPEndPoint peer, bool udp) => Record(tx, frame, peer, udp, false);
    private void Record(bool tx, DoipFrame frame, IPEndPoint peer, bool udp, bool late)
    {
        lock (sync)
        {
            bool addressed = frame.Type is >= 0x8001 and <= 0x8003 && frame.Payload.Length >= 4;
            Write(new
            {
                v = 1,
                kind = "frame",
                t = DateTime.UtcNow,
                mono_us = clock.Elapsed.Ticks / 10,
                op = active && !late ? operation : 0,
                dir = tx ? "tx" : "rx",
                ch = udp ? "udp" : "tcp",
                doip = $"0x{frame.Type:X4}",
                peer = peer.Address.ToString(),
                port = peer.Port,
                sa = addressed ? $"0x{frame.Source:X4}" : null,
                ta = addressed ? $"0x{frame.Target:X4}" : null,
                uds = addressed && frame.Type == 0x8001 ? Convert.ToHexString(frame.Uds) : null,
                ack = addressed && frame.Type != 0x8001 && frame.Uds.Length > 0 ? $"0x{frame.Uds[0]:X2}" : null,
                wire = Convert.ToHexString(frame.Encode()),
                note = late ? "late response" : frame.Type switch { 5 => "routing activation", 6 => "routing result", 7 or 8 => "alive check", 0x8001 => "diagnostic message", 0x8002 => "ACK", 0x8003 => "NACK", _ => "identification" }
            });
        }
    }
    public void Dispose() { lock (sync) file.Dispose(); }
}

public sealed class TraceFile
{
    public JsonObject Header { get; }
    public IReadOnlyList<JsonObject> Records { get; }
    public TraceFile(string path)
    {
        var lines = File.ReadLines(path).Select(line => JsonNode.Parse(line)?.AsObject() ?? throw new InvalidDataException("Empty trace record.")).ToArray();
        if (lines.Length == 0 || (string?)lines[0]["kind"] != "session" || (int?)lines[0]["v"] != 1)
            throw new InvalidDataException("Missing session header.");
        Header = lines[0];
        if ((int?)Header["tester"] is not (>= 0xe00 and <= 0xfff) ||
            !IPAddress.TryParse((string?)Header["adapter"],out _) || !IPAddress.TryParse((string?)Header["gateway"],out _) ||
            string.IsNullOrEmpty((string?)Header["version"]) || string.IsNullOrEmpty((string?)Header["profile"]))
            throw new InvalidDataException("Invalid session metadata.");
        Records = lines[1..];
    }
    internal static DoipFrame Decode(JsonObject row)
    {
        var frame = DoipFrame.Decode(Convert.FromHexString((string)row["wire"]!));
        if ((string?)row["doip"] != $"0x{frame.Type:X4}" || (string?)row["dir"] is not ("tx" or "rx") ||
            (string?)row["ch"] is not ("tcp" or "udp")) throw new InvalidDataException("Frame metadata mismatch.");
        if (frame.Type is >= 0x8001 and <= 0x8003 &&
            (frame.Payload.Length < 5 || (string?)row["sa"] != $"0x{frame.Source:X4}" || (string?)row["ta"] != $"0x{frame.Target:X4}" ||
             (frame.Type == 0x8001 && (string?)row["uds"] != Convert.ToHexString(frame.Uds)) ||
             (frame.Type != 0x8001 && (string?)row["ack"] != $"0x{frame.Uds[0]:X2}")))
            throw new InvalidDataException("Diagnostic fields mismatch.");
        return frame;
    }
    internal static bool Template(string template)
    {
        if(template=="devices -l")return true;
        var args=template.Split(' ');
        if(args is not ["-s","***",..])return false;
        args[1]="MASK";
        return Adb.AdbPolicy.Allowed(args,"MASK");
    }
    public IReadOnlyList<string> Audit(IEnumerable<Hazard> hazards, IEnumerable<(ushort,ushort)>? driveSafe = null)
    {
        List<string> errors = [];
        ReadOnlyGuard guard = new(hazards, _ => { }, IPAddress.TryParse((string?)Header["adapter"],out var local) && IPAddress.IsLoopback(local) ? driveSafe : null);
        RequestLoad load = new();
        int? active = null;
        OperationContext state = default;
        long last = -1;
        for (int i = 0; i < Records.Count; i++)
        {
            var row = Records[i];
            try
            {
                long time = (long)row["mono_us"]!;
                int op = (int)row["op"]!;
                if (time < last) throw new InvalidDataException("Non-monotonic timestamp.");
                last = time;
                switch ((string?)row["kind"])
                {
                    case "begin" when active == null && op > 0: active = op; state = row["state"]?.Deserialize<OperationContext>() ?? default; break;
                    case "end" when active == op: active = null; break;
                    case "unsupported" when active==null && op>0 && row["dids"]?.Deserialize<ushort[]>() is {Length: >0 and <=8}: break;
                    case "ambiguous" when active == op:
                    case "rejected": break;
                    case "adb":
                        if(row.Count!=11 || (int?)row["v"]!=1 || (string?)row["ch"]!="adb" || (string?)row["dir"]!="rx" ||
                            op!=0 || !DateTime.TryParse((string?)row["t"],out _) || !Template((string)row["template"]!) ||
                            (int?)row["exit"]==null || (int?)row["size"] is null or <0 or >2097152 ||
                            (string?)row["hash"] is not {Length:64} hash || !hash.All(Uri.IsHexDigit))
                            throw new InvalidDataException("Invalid ADB record");
                        break;
                    case "frame":
                        var frame = Decode(row);
                        if ((string?)row["dir"] == "tx")
                        {
                            guard.Validate(frame.Encode(), (string?)row["ch"] == "udp", (ushort)(int)Header["tester"]!, state with { Active = active == op });
                            if (frame.Type == 0x8001)
                            {
                                ushort[] dids = frame.Uds[0] == 0x22 ? Enumerable.Range(0, frame.Uds.Length / 2)
                                    .Select(k => System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(frame.Uds[(1 + 2 * k)..])).ToArray() : [];
                                load.Record(time, state.Moving, dids);
                            }
                        }
                        break;
                    default: throw new InvalidDataException("Invalid operation or event.");
                }
            }
            catch (Exception e) when (e is JsonException or GuardViolation or InvalidDataException or FormatException or InvalidOperationException or ArgumentException or NullReferenceException)
            { errors.Add($"line {i + 2}: {e.Message}"); }
        }
        if (active != null) errors.Add("Unclosed operation.");
        return errors;
    }
}

public sealed class ReplayChannel(TraceFile trace) : IDiagChannel
{
    private int cursor;
    public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (cursor < trace.Records.Count &&
            !((string?)trace.Records[cursor]["dir"] == "tx" && (string?)trace.Records[cursor]["doip"] == "0x8001")) cursor++;
        if (cursor == trace.Records.Count) throw new EndOfStreamException();
        int op = (int)trace.Records[cursor]["op"]!;
        List<DiagReply> replies = [];
        bool matched = false;
        while (cursor < trace.Records.Count)
        {
            var row = trace.Records[cursor++];
            if ((int?)row["op"] != op) continue;
            if ((string?)row["kind"] == "end" && matched) return Task.FromResult<IReadOnlyList<DiagReply>>(replies);
            if ((string?)row["kind"] != "frame") continue;
            var frame = TraceFile.Decode(row);
            if (frame.Type is not (0x8001 or 0x8003)) continue;
            if ((string?)row["dir"] == "tx")
            {
                if (frame.Target != target || !frame.Uds.SequenceEqual(request.Uds)) throw new InvalidDataException("Replay request mismatch.");
                matched = true;
            }
            else if (matched && (frame.Source == target || target == ReadOnlyGuard.Functional) &&
                    !(frame.Uds.Length == 3 && frame.Uds[0] == 0x7f && frame.Uds[2] == 0x78))
                replies.Add(frame.Type == 0x8003 ? new(frame.Source, [], frame.Uds[0]) : new(frame.Source, frame.Uds.ToArray()));
        }
        throw new InvalidDataException("Incomplete replay operation.");
    }
}
