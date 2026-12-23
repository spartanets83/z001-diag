using System.IO.Compression;
using System.Text;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Storage;

public sealed class TraceWriter : IExchangeLog, IDisposable
{
    private readonly StreamWriter file;
    private readonly TimeProvider clock;
    private readonly long start;
    private long Micros=>clock.GetElapsedTime(start).Ticks/10;
    private DateTime Now=>clock.GetUtcNow().UtcDateTime;
    private readonly MemoryStream pending=new();
    private bool compact;
    private long lastFlush;
    private readonly object sync = new();
    private int operation;
    private bool active;

    public TraceWriter(string path, IPAddress local, IPAddress gateway, ushort tester, string profile, bool demo = false,TimeProvider? time=null)
    {
        clock=time??TimeProvider.System;
        start=clock.GetTimestamp();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        Write(new
        {
            v = 1,
            kind = "session",
            version = "1.0.0-rc.10",
            data_version = "1",
            profile, demo,
            adapter = local.ToString(),
            gateway = gateway.ToString(),
            tester,
            t = Now
        });
    }
    public void Compact(bool enabled)
    {
        lock(sync)
        {
            Flush();
            compact=enabled;
        }
    }
    public void Flush()
    {
        lock(sync)
        {
            if(pending.Length==0)return;
            TraceBlocks.Send(file,pending);
            ((FileStream)file.BaseStream).Flush(true);
            lastFlush=Micros;
        }
    }
    private void Write(object value)
    {
        if(!compact){file.WriteLine(JsonSerializer.Serialize(value));return;}
        byte[] line=JsonSerializer.SerializeToUtf8Bytes(value);
        if(pending.Length+line.Length+1>512*1024)Flush();
        if(line.Length>=512*1024){file.WriteLine(Encoding.UTF8.GetString(line));return;}
        pending.Write(line);
        pending.WriteByte(10);
        if(!active && Micros-lastFlush>=1_000_000)Flush();
    }
    public void Operation(bool opened) => Operation(opened, default);
    public void Operation(bool opened, OperationContext state)
    {
        lock (sync)
        {
            if (opened) operation++;
            active = opened;
            Write(new { v = 1, kind = opened ? "begin" : "end", op = operation, state, t = Now, mono_us = Micros });
        }
    }
    public void Unsupported(ushort target,ushort[] dids)
    {
        lock(sync)Write(new {v=1,kind="unsupported",op=operation,t=Now,
            mono_us=Micros,target,dids});
    }
    public void Ambiguous(ushort target, ushort[] dids, byte nrc)
    {
        lock (sync) Write(new { v = 1, kind = "ambiguous", op = operation, t = Now,
            mono_us = Micros, target, dids, nrc });
    }
    public void Multimedia(string template,int exit,int size,string hash)
    {
        if(!TraceFile.Template(template))throw new InvalidDataException("ADB");
        lock(sync)Write(new {v=1,kind="adb",ch="adb",dir="rx",op=0,t=Now,mono_us=Micros,template,exit,size,hash});
    }
    public void Reject(string reason)
    {
        lock (sync) Write(new { v = 1, kind = "rejected", op = operation, t = Now, mono_us = Micros, note = reason });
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
                t = Now,
                mono_us = Micros,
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
    public void Dispose()
    {
        lock(sync)
        {
            try { Flush(); }
            finally { file.Dispose(); }
        }
    }
}

// One JSON line per bounded block. Compression happens after privacy projection.
public sealed class TraceBlocks(TextWriter destination):TextWriter
{
    private readonly MemoryStream pending=new();
    private bool header=true;
    public override Encoding Encoding=>Encoding.UTF8;
    internal static void Send(TextWriter writer,MemoryStream buffer)
    {
        if(buffer.Length==0)return;
        using var bytes=new MemoryStream();
        using(var br=new BrotliStream(bytes,CompressionLevel.Fastest,true))
            br.Write(buffer.GetBuffer(),0,(int)buffer.Length);
        writer.WriteLine(JsonSerializer.Serialize(new {v=1,kind="br",size=buffer.Length,body=bytes.ToArray()}));
        buffer.SetLength(0);
    }
    public override void WriteLine(string? value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if(header){destination.WriteLine(value);header=false;return;}
        var bytes=Encoding.UTF8.GetBytes(value);
        if(pending.Length+bytes.Length+1>524288)Flush();
        if(bytes.Length>=524288){destination.WriteLine(value);return;}
        pending.Write(bytes);
        pending.WriteByte(10);
    }
    public override void Flush()=>Send(destination,pending);
    protected override void Dispose(bool disposing)
    {
        if(disposing){Flush();destination.Dispose();}
        base.Dispose(disposing);
    }
}

public sealed class TraceFile
{
    public bool Streaming=>Records is StreamRows;
    private sealed class StreamRows(string path):IReadOnlyList<JsonObject>
    {
        public IEnumerator<JsonObject> GetEnumerator()=>Read(path).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
        public JsonObject this[int index]=>Read(path).ElementAt(index);
        public int Count=>Read(path).Count();
        private static IEnumerable<JsonObject> Read(string path)
        {
            long expanded=0;
            foreach(string line in Lines(path).Skip(1))
            {
                if(Partial(line))yield break;
                var row=JsonNode.Parse(line)?.AsObject()??throw new InvalidDataException();
                if((string?)row["kind"]!="br"){yield return row;continue;}
                int size=(int?)row["size"]??0;
                if(size is <=0 or >524288 || line.Length>1048576 || (expanded+=size)>4L*1024*1024*1024)
                    throw new InvalidDataException("Trace block size");
                var bytes=new byte[size];
                if(!BrotliDecoder.TryDecompress(Convert.FromBase64String((string?)row["body"]??""),bytes,out int count)
                    || count!=size || bytes[^1]!=10)throw new InvalidDataException("Trace block");
                using var reader=new StringReader(new UTF8Encoding(false,true).GetString(bytes));
                while(reader.ReadLine() is {} inner)
                {
                    var entry=JsonNode.Parse(inner,documentOptions:new(){MaxDepth=48,AllowDuplicateProperties=false})?.AsObject()
                        ??throw new InvalidDataException();
                    if((string?)entry["kind"]=="br")throw new InvalidDataException("Nested trace block");
                    yield return entry;
                }
            }
        }
    }
    public JsonObject Header { get; }
    public IReadOnlyList<JsonObject> Records { get; }

    // Trip 3: a report or support bundle made while connected read the trace the writer still holds open.
    // Windows refuses File.ReadLines then (sharing violation), so the trace is opened with read/write sharing.
    // A line is returned with its '\n' when complete; the writer's last, still unterminated line is returned
    // without it and skipped by the readers when it is not valid JSON yet.
    private static IEnumerable<string> Lines(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(stream,new UTF8Encoding(false));
        var line=new StringBuilder();
        char[] block=new char[8192];
        int count;
        while((count=reader.Read(block,0,block.Length))>0)
        {
            int start=0;
            for(int i=0;i<count;i++)
            {
                if(block[i]!='\n')continue;
                line.Append(block,start,i-start+1);
                start=i+1;
                var text=line.ToString();
                line.Clear();
                yield return text;
            }
            line.Append(block,start,count-start);
        }
        if(line.Length>0)yield return line.ToString();
    }

    private static bool Partial(string line)
    {
        if(line.EndsWith('\n'))return false;
        try {JsonNode.Parse(line);return false;}
        catch(JsonException){return true;}
    }
    public TraceFile(string path)
    {
        Header=JsonNode.Parse(Lines(path).FirstOrDefault()?.TrimEnd('\n')??"null")?.AsObject()
            ?? throw new InvalidDataException("Missing session header.");
        if((string?)Header["kind"]!="session" || (int?)Header["v"]!=1)throw new InvalidDataException();
        if ((int?)Header["tester"] is not (>= 0xe00 and <= 0xfff) ||
            !IPAddress.TryParse((string?)Header["adapter"],out _) || !IPAddress.TryParse((string?)Header["gateway"],out _) ||
            string.IsNullOrEmpty((string?)Header["version"]) || string.IsNullOrEmpty((string?)Header["profile"]))
            throw new InvalidDataException("Invalid session metadata.");
        Records=new StreamRows(path);
        if(new FileInfo(path).Length>4*1024*1024)return;
        List<JsonObject> small=[];
        foreach(var line in Lines(path).Skip(1))
        {
            if(Partial(line))break;
            var row=JsonNode.Parse(line)?.AsObject()??throw new InvalidDataException();
            if((string?)row["kind"]=="br")return;
            small.Add(row);
        }
        Records=small;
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
        int i=-1;
        foreach(var row in Records)
        {
            i++;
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
    private readonly IEnumerator<JsonObject> cursor=trace.Records.GetEnumerator();
    private readonly HashSet<ushort> uncertain=[];
    public bool CanProbe(ushort target)=>!uncertain.Contains(target);
    public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int? op=null;
        List<DiagReply> replies = [];
        bool matched = false;
        while(cursor.MoveNext())
        {
            var row=cursor.Current;
            if(op==null)
            {
                if((string?)row["dir"]!="tx" || (string?)row["doip"]!="0x8001")continue;
                op=(int)row["op"]!;
            }
            if ((int?)row["op"] != op) continue;
            if ((string?)row["kind"] == "end" && matched)
            {
                if(replies.Count==0) uncertain.Add(target);
                return Task.FromResult<IReadOnlyList<DiagReply>>(replies);
            }
            if ((string?)row["kind"] != "frame") continue;
            var frame = TraceFile.Decode(row);
            if (frame.Type is not (0x8001 or 0x8003)) continue;
            if ((string?)row["dir"] == "tx")
            {
                if (frame.Target != target || !frame.Uds.SequenceEqual(request.Uds)) throw new InvalidDataException("Replay request mismatch.");
                matched = true;
            }
            else if (matched && (string?)row["note"]!="late response" && (frame.Source == target || target == ReadOnlyGuard.Functional) &&
                    !(frame.Uds.Length == 3 && frame.Uds[0] == 0x7f && frame.Uds[2] == 0x78))
                replies.Add(frame.Type == 0x8003 ? new(frame.Source, [], frame.Uds[0]) : new(frame.Source, frame.Uds.ToArray()));
        }
        throw new InvalidDataException("Incomplete replay operation.");
    }
}
