using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public enum Step { Udp, Announced, Silent, Tcp, Activated, Busy, Lost, Retrying, Failed, Changed, Idle, Low, Stopped, SpeedLost, Moving, Closed }
public sealed record State(string? Power, decimal? Volts, decimal? Speed, bool? Park, bool Charging);

public sealed partial class Connection : IDiagChannel, IAsyncDisposable
{
    private readonly Catalog data;
    private readonly Discovery discovery;
    private readonly List<IPAddress> candidates;
    private readonly ReadOnlyGuard guard;
    private readonly IExchangeLog trace;
    private readonly ushort tester;
    private readonly TimeProvider time;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly HashSet<ushort> extended = [];
    private DiagnosticChannel? channel;
    private long touched;
    public Action<FrameFault>? Fault { get; set; }
    public Action<Step> Notify { get; set; } = _ => { };
    public Safety Safety { get; private set; }
    public void UpdateSafety(Safety safety) => Safety = safety;
    public string Vin { get; private set; } = "";
    public ushort Gateway => channel!.Gateway;
    public IPAddress? Address => channel?.Address;
    public GatewayAnnouncement? Announcement { get; private set; }
    public bool Connected => channel != null;
    public State Status { get; private set; } = new(null, null, null, null, false);
    public bool Stop => Status.Volts < Safety.Stop || Moving || speedLost || pendingIdentity;
    private volatile bool pendingIdentity;
    private bool reconnecting;
    internal bool AwaitingIdentity=>pendingIdentity;
    internal bool IsSpeed(ushort target,ushort did)=>(target,did)==speedKey;
    public event Action<string>? Identified;
    public bool Idle => time.GetElapsedTime(touched).TotalSeconds >= Safety.Idle;
    public void Touch() => touched = time.GetTimestamp();
    public static ushort Hex(string s) => Convert.ToUInt16(s, 16);

    public Connection(Catalog data, string profile, ISelectedAdapter card, IPAddress? manual, IExchangeLog trace,
        Action<string> reject, Safety safety, int? port = null, ushort? tester = null, TimeProvider? time = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.data = data;
        this.trace = trace;
        this.time = time ?? TimeProvider.System;
        this.delay = delay ?? Task.Delay;
        Safety = safety;
        var settings = data.Get("vehicles", profile)["doip"]!;
        this.tester = tester ?? Hex((string)settings["tester_address"]!["value"]!);
        candidates = IPAddress.IsLoopback(card.Address) ? [manual ?? card.Address] :
            settings["gateway_ips"]!.AsArray().Select(n => IPAddress.Parse((string)n!["ip"]!)).ToList();
        if (manual != null && !candidates.Contains(manual)) candidates.Add(manual);
        var speed = data.Get("signals","vddm_speed");
        speedKey = (Hex(speed["modules"]![0]!.ToString()), Hex(speed["did"]!.ToString()));
        guard = new(data.Hazards, reject, data.DriveSafe);
        discovery = new(card, guard, this.tester, port ?? (int)settings["port"]!);
    }

    private readonly (ushort,ushort) speedKey;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(ushort,ushort),bool> stationary = new();
    private volatile bool speedLost;
    public bool SpeedLost => speedLost;
    public bool CanDrive(ushort target, ushort did) =>
        (target,did)==speedKey || !speedLost && stationary.ContainsKey((target,did));

    public Func<CancellationToken,Task<bool>>? RequestParkConfirmation { get; set; }

    public async Task EnsureStationary(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Status.Volts < Safety.Stop) throw new InvalidOperationException(nameof(Step.Stopped));
        if (Moving) throw new GuardViolation(nameof(Step.Moving));
        if (speedLost && !pendingIdentity && Status is { Speed:0, Park:not false } &&
            RequestParkConfirmation is {} ask && await ask(token))
        {
            token.ThrowIfCancellationRequested();
            await Signal("vddm_speed",token);
            if (ConfirmStopped()) await CheckPower(token);
        }
        if (Status.Volts < Safety.Stop) throw new InvalidOperationException(nameof(Step.Stopped));
        if (Moving) throw new GuardViolation(nameof(Step.Moving));
        if (speedLost || pendingIdentity) throw new InvalidOperationException(nameof(Step.SpeedLost));
    }

    public bool ConfirmStopped()
    {
        if (Moving || Status.Park==false || Status.Speed!=0) return false;
        speedLost=false;
        return true;
    }

    private async Task PrepareDrive(CancellationToken token, DiagnosticChannel? recovering=null)
    {
        if (Moving || Status is not { Speed:0, Park:not false }) return;
        foreach (var signal in data.Rows("signals").Where(r => (bool?)r["drive_safe"]==true))
        {
            var key=(Hex(signal["modules"]![0]!.ToString()),Hex(signal["did"]!.ToString()));
            if (key==speedKey || stationary.ContainsKey(key) || data.Hazards.Any(h=>(h.Target,h.Did)==key)) continue;
            if (Moving || speedLost) break;
            await ReadSignal(signal["id"]!.ToString(),token,recovering);
        }
    }

    public event Action<ushort,ushort[],byte>? Ambiguous;
    internal void Unsupported(ushort address,ushort[] dids)=>trace.Unsupported(address,dids);
    internal sealed class IdentityCache(string key)
    {
        public string Key { get; } = key;
        public Dictionary<(ushort,string),Field> Values { get; } = [];
    }
    internal IdentityCache? CachedIdentity { get; private set; }
    public bool CanProbe(ushort target)=>channel?.CanProbe(target)==true && !SingleOnly.Contains(target);
    internal HashSet<ushort> SingleOnly { get; } = [];
    internal IdentityCache BeginIdentity(string key)
    {
        if (CachedIdentity?.Key != key) CachedIdentity = new(key);
        return CachedIdentity;
    }

    private async Task<DiagnosticChannel> Open(CancellationToken token)
    {
        CachedIdentity = null;
        SingleOnly.Clear();
        stationary.Clear();
        noScaling.Clear();
        Status=new(null,null,null,null,false);
        speedLost=false;
        pendingIdentity=true;
        var opened = await DiagnosticChannel.OpenAsync(discovery,candidates,tester,guard,trace,new(true),token);
        opened.StationaryRead = CanDrive;
        opened.Moving = () => Moving || speedLost;
        opened.Ambiguous = (address,dids,nrc) => Ambiguous?.Invoke(address,dids,nrc);
        return opened;
    }

    public async Task Connect(CancellationToken token)
    {
        if (Connected) throw new InvalidOperationException();
        Notify(Step.Udp);
        var announcement = await discovery.IdentifyUdpAsync(candidates[0], (tx, f, e) => trace.Frame(tx, f, e, true), token);
        Announcement = announcement;
        Notify(announcement == null ? Step.Silent : Step.Announced);
        if (announcement != null) candidates.Insert(0, announcement.Address);
        Notify(Step.Tcp);
        try { channel = await Open(token); }
        catch (RoutingRefused e) when (e.Code is 1 or 3) { Notify(Step.Busy); throw; }
        Notify(Step.Activated);
        Touch();
        Vin=announcement?.Vin??"";
        reconnecting=false;
        await Refresh(token);
    }

    private async Task IdentifyStopped(DiagnosticChannel current,CancellationToken token)
    {
        if(!pendingIdentity || Moving || speedLost || Status.Speed!=0)return;
        var observed=await GetVin(current,token);
        if((reconnecting && (Vin.Length!=17 || observed!=Vin)) ||
            (Vin.Length==17 && observed!=null && observed!=Vin))
        {
            Notify(Step.Changed);
            await DisposeAsync();
            throw new InvalidOperationException(nameof(Step.Changed));
        }
        Vin=observed??Vin;
        await PrepareDrive(token,current);
        pendingIdentity=false;
        Identified?.Invoke(Vin);
    }

    private async Task<string?> GetVin(DiagnosticChannel current, CancellationToken token)
    {
        string did = (string)data.Rows("dids").Single(r => (string?)r["name_en"] == "VIN")["did"]!;
        var reply = await current.ReadAsync(current.Gateway, ReadRequest.Identifiers(Hex(did)), token);
        return reply.FirstOrDefault()?.Bytes is [0x62, _, _, ..] bytes && bytes.Length == 20
            ? Encoding.ASCII.GetString(bytes, 3, 17) : null;
    }

    internal Reading DecodeSignal(System.Text.Json.Nodes.JsonObject row,byte[]? bytes,byte? nrc=null)
    {
        return Decoder.Decode(row,bytes,nrc);
    }

    public Task<Reading> Signal(string name, CancellationToken token) => ReadSignal(name,token,null);

    private async Task<Reading> ReadSignal(string name,CancellationToken token,DiagnosticChannel? recovering)
    {
        var row = data.Get("signals", name);
        ushort target=Hex((string)row["modules"]![0]!);
        ushort did=Hex((string)row["did"]!);
        if ((target,did)!=speedKey) target=Resolve(target);
        var request=ReadRequest.Identifiers(did);
        Reading decoded;
        for (int attempt=0;;attempt++)
        {
            if (Present(target)==false && (target,did)!=speedKey) { decoded=DecodeSignal(row,null); break; }
            var result = recovering==null ? await ReadAsync(target,request,token) : await recovering.ReadAsync(target,request,token);
            if (recovering!=null) Seen(target,request,result);
            decoded=DecodeSignal(Decoder.ForModule(row,target.ToString("X4")), result.FirstOrDefault()?.Bytes is [0x62, _, _, ..] b ? b[3..] : null);
            if ((target,did)!=speedKey || decoded is {Status:ReadingStatus.Value,Value:decimal} || attempt==1) break;
            // Re-enter the channel so late replies drain and the normal rate limits apply.
            token.ThrowIfCancellationRequested();
        }
        await ObserveSafety(target,did,decoded);
        return decoded;
    }

    internal async Task ObserveSafety(ushort target,ushort did,Reading reading)
    {
        if ((target,did)==speedKey && reading is not {Status:ReadingStatus.Value,Value:decimal})
        {
            bool first=!speedLost;
            speedLost=true;
            if(first) Notify(Step.SpeedLost);
            return;
        }
        if (reading is not {Status: ReadingStatus.Value,Value:decimal value}) return;
        if (!Moving && !speedLost && Status is {Speed:0,Park:not false} && data.DriveSafe.Contains((target,did)))
            stationary[(target,did)]=true;
        bool Match(string name)
        {
            var row=data.Get("signals",name);
            return Hex((string)row["modules"]![0]!)==target && Hex((string)row["did"]!)==did;
        }
        if (Match("vddm_speed"))
        {
            bool wasMoving=Moving;
            Status=Status with {Speed=value};
            if (value>0 && !wasMoving)
            {
                Notify(Step.Moving);
                if (extended.Count>0) await EndExtended();
            }
        }
        if (Match("supply_v_dd02") || Match("low_volt_rail"))
        {
            Status=Status with {Volts=value};
            if (value<Safety.Stop && extended.Count>0) await EndExtended();
        }
    }

    public async Task Refresh(CancellationToken token)
    {
        var wasMoving=Moving;
        var nextSpeed=(await Signal("vddm_speed",token)).Value as decimal?;
        if(speedLost || nextSpeed==null)return;
        if(Moving)
        {
            if(!wasMoving)return;
            var low=data.Get("signals","low_volt_rail");
            if (!CanDrive(Hex(low["modules"]![0]!.ToString()),Hex(low["did"]!.ToString()))) return;
            var rail = (await Signal("low_volt_rail", token)).Value as decimal?;
            Status = Status with { Speed = nextSpeed ?? Status.Speed, Volts = rail, Park = null };
            if (rail < Safety.Stop) Notify(Step.Stopped);
            return;
        }
        await IdentifyStopped(channel!,token);
        await CheckPower(token);
    }

    private async Task CheckPower(CancellationToken token)
    {
        var power = (await Signal("power_mode", token)).Value as string;
        var volts = (await Signal("supply_v_dd02", token)).Value as decimal? ??
            (await Signal("low_volt_rail", token)).Value as decimal?;
        bool charging = volts < Safety.Warn && (await Signal("charge_state", token)).Value as string == "charging";
        var speed=Status.Speed;
        bool? park = !Moving && data.Rows("signals").Any(x => (string?)x["id"] == "park")
            ? (await Signal("park", token)).Value?.ToString() == "P" : null;
        Status = new(power, volts, speed, park, charging);
        if (volts < Safety.Stop) Notify(Step.Stopped);
        else if (volts < Safety.Warn && !charging) Notify(Step.Low);
    }

    private static bool Transport(Exception e, CancellationToken token) => !token.IsCancellationRequested &&
        e is IOException or SocketException or ChannelClosedException or InvalidDataException or OperationCanceledException;

    public async Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token)
    {
        if (request.Uds[0] == 0x22)
            for(int i=1;i<request.Uds.Length;i+=2)
            {
                ushort did=System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(request.Uds[i..]);
                if (localBlocks.Contains((target,did)) || target==ReadOnlyGuard.Functional && localBlocks.Any(p=>p.Item2==did))
                    throw new GuardViolation("RES-02");
            }
        if (Moving && request.Uds[0] != 0x22) throw new GuardViolation(nameof(Step.Moving));
        Exception? failure = null;
        Exception? original = null;
        for (int attempt = 0; attempt <= 5; attempt++)
        {
            if (attempt > 0)
            {
                Notify(Step.Retrying);
                int seconds = attempt switch { 1 when failure is InvalidDataException => 2, <= 2 => 5, _ => 10 };
                await delay(TimeSpan.FromSeconds(seconds), token);
            }
            try
            {
                if (channel == null)
                {
                    if (Moving || extended.Count > 0) throw new InvalidOperationException(nameof(Step.Lost));
                    channel = await Open(token);
                    reconnecting=true;
                    await ReadSignal("vddm_speed",token,channel);
                    if(speedLost)throw new InvalidOperationException(nameof(Step.SpeedLost));
                    await IdentifyStopped(channel,token);
                    if(pendingIdentity)throw new GuardViolation(nameof(Step.Moving));
                    Notify(Step.Activated);
                }
                if(pendingIdentity && (target!=speedKey.Item1 || !request.Uds.SequenceEqual(ReadRequest.Identifiers(speedKey.Item2).Uds)))
                    throw new GuardViolation(nameof(Step.Moving));
                if(attempt>0)SingleOnly.Add(target);
                var replies = await channel.ReadAsync(target, request, token);
                Seen(target, request, replies);
                if (replies.FirstOrDefault()?.Bytes is [0x50, 3, ..]) extended.Add(target);
                return replies;
            }
            catch (Exception e) when (Transport(e, token))
            {
                if (channel != null) await channel.DisposeAsync();
                channel = null;
                failure = e;
                if (TransportMessage.Cause(e) is { } fault)
                {
                    original ??= e;
                    Fault?.Invoke(fault);
                }
                Notify(e is RoutingRefused { Code: 1 or 3 } ? Step.Busy : Step.Lost);
            }
        }
        Notify(Step.Failed);
        throw new IOException(nameof(Step.Failed), original ?? failure);
    }

    public async ValueTask DisposeAsync()
    {
        if (channel == null) { await EndExtended(); return; }
        try
        {
            if (extended.Count > 0) await EndExtended();
        }
        catch (Exception e) when (Transport(e, default)) { Notify(Step.Lost); }
        finally
        {
            await channel.DisposeAsync();
            channel = null;
            Notify(Step.Closed);
        }
    }
}
