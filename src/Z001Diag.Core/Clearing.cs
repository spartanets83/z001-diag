using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json.Serialization;
using Z001Diag.Protocols;
using static Z001Diag.Protocols.ReadRequest;

namespace Z001Diag.Core;

/// <summary>
/// rc.10: the outcome of 0x14 FFFFFF for one module. Before and After are the fault and history codes read with 0x19 02
/// right before and right after the request. State is one of:
/// cleared, returned (codes were found again at once), refused (NRC or NACK), unknown (sent, no answer), unread (the module
/// accepted, the codes could not be read again); not sent: empty, changed (a code without a saved snapshot), unreadable.
/// </summary>
public sealed record ClearResult(string Address,string Module,DateTime At,string State,string[] Before,string[]? After=null,
    byte? Nrc=null,byte? Nack=null,bool Extended=false)
{
    [JsonIgnore] public bool Sent=>State is "cleared" or "returned" or "refused" or "unknown" or "unread";
    [JsonIgnore] public bool Accepted=>State is "cleared" or "returned" or "unread";
}

public sealed partial class Connection
{
    private void RequireParked(bool consent,bool confirmedPark)
    {
        if (!consent || Moving || Stop || SpeedLost || Status.Park==false || Status.Volts<Safety.Stop ||
            Status is not { Speed:0, Park:true } && !confirmedPark)
            throw new GuardViolation("SAFE-03");
    }

    /// <summary>The conditions of clearing, checked before anything is written to the session or sent to the car.</summary>
    public async Task ReadyToClear(bool consent,bool confirmedPark,CancellationToken token)
    {
        await EnsureStationary(token);
        await Refresh(token);
        RequireParked(consent,confirmedPark);
    }

    /// <summary>
    /// Sends 0x14 FFFFFF to one module once. It is never repeated by itself and cannot be cancelled after it was sent.
    /// Null means no answer: the outcome is unknown and only a new read of the codes tells it.
    /// </summary>
    public async Task<DiagReply?> ClearFaults(ushort target,bool consent,bool confirmedPark,CancellationToken token)
    {
        if (target is < 0x1000 or >= ReadOnlyGuard.Functional) throw new GuardViolation("SAFE-03");
        await ReadyToClear(consent,confirmedPark,token);
        await transition.WaitAsync(token);
        try
        {
            RequireParked(consent,confirmedPark);
            if (extended.Any(x=>x!=target)) throw new GuardViolation("SAFE-03");
            var link=channel ?? throw new InvalidOperationException(nameof(Step.Lost));
            var state=new OperationContext(true,Consent:true,StationaryInPark:Status is { Speed:0, Park:true } ? true : null,
                ParkingConfirmed:confirmedPark,Clearing:true);
            token.ThrowIfCancellationRequested();
            try
            {
                var replies=await link.ExecuteAsync(target,ReadRequest.ClearFaults(),RequestPriority.User,state,CancellationToken.None);
                return replies.FirstOrDefault();
            }
            catch (Exception e) when (Transport(e,default))
            {
                await link.DisposeAsync();
                if (ReferenceEquals(channel,link)) channel=null;
                Notify(Step.Lost);
                return null;
            }
        }
        finally { transition.Release(); }
    }
}

public sealed partial class FaultReader
{
    public Action<ClearResult>? Cleared { get; set; }
    /// <summary>The pause between the answer to 0x14 and the new read, so that the module's own tests can run once.</summary>
    public TimeSpan Settle { get; init; }=TimeSpan.FromSeconds(1);

    private static bool Counts(string[] categories)=>
        categories.Any(c=>c is "active" or "confirmed" or "pending" or "lamp" or "permanent" or "history");

    /// <summary>The fault and history codes of a module: what clearing is about.</summary>
    public static Fault[] Stored(FaultCheck check,string address)=>
        check.Codes.Where(c=>c.Address==address && (c.IsFault || c.IsHistory)).ToArray();

    /// <summary>A module may be cleared when its codes were read and the snapshot of each of them is saved in the session.</summary>
    public static bool Backed(FaultCheck check,string address)=>
        check.Modules.Find(m=>m.Address==address) is { Available: not null } && Stored(check,address) is { Length: > 0 } codes &&
        codes.All(c=>check.Details.Any(d=>d.Address==address && d.Code==c.Code));

    /// <summary>
    /// Clears the chosen modules one by one: reads the codes again, stops at a code that has no saved snapshot, sends 0x14
    /// once, reads the codes again. An NRC 0x7E or 0x7F (not in this session) is followed by one more try in the extended
    /// session; any other refusal is final. The results go to <paramref name="after"/>.
    /// </summary>
    public async Task Clear(FaultCheck before,FaultCheck after,IReadOnlyCollection<string> targets,bool confirmedPark,CancellationToken token)
    {
        if (channel is not Connection link) throw new InvalidOperationException(nameof(Connection.ClearFaults));
        var results=after.Clears??=[];
        byte mask=Mask(before);
        var modules=before.Modules.Where(m=>targets.Contains(m.Address)).ToArray();
        var elapsed=Stopwatch.StartNew();
        foreach (var module in modules)
        {
            token.ThrowIfCancellationRequested();
            string address=module.Address;
            ExceptionDispatchInfo? failure=null;
            var result=new ClearResult(address,module.Module,DateTime.UtcNow,"unreadable",[]);
            var now=await Real(address,mask,token);
            if (now!=null)
            {
                result=result with { Before=now };
                if (now.Length==0) result=result with { State="empty" };
                else if (!Backed(before,address) || now.Except(Stored(before,address).Select(c=>c.Code)).Any())
                    result=result with { State="changed" };
                else
                {
                    ushort target=Connection.Hex(address);
                    result=result with { At=DateTime.UtcNow };
                    var reply=await link.ClearFaults(target,true,confirmedPark,token);
                    if (reply?.Bytes is [0x7f,0x14,0x7e or 0x7f])
                    {
                        try
                        {
                            await link.BeginExtended(target,true,confirmedPark,token);
                            result=result with { Extended=true, At=DateTime.UtcNow };
                            reply=await link.ClearFaults(target,true,confirmedPark,token);
                        }
                        // The module gave no extended session, or the conditions changed: the first refusal stays the answer.
                        catch (Exception e) when (e is InvalidOperationException or GuardViolation or OperationCanceledException or
                            IOException or InvalidDataException) { failure=e is InvalidOperationException ? null : ExceptionDispatchInfo.Capture(e); }
                        finally
                        {
                            try { await link.EndExtended(); }
                            catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or InvalidOperationException or
                                System.Net.Sockets.SocketException or System.Threading.Channels.ChannelClosedException) { }
                        }
                    }
                    if (reply is { Nack: not null } || reply?.Bytes is [0x7f,..])
                        result=result with { State="refused", Nack=reply.Nack, Nrc=reply.Bytes is [0x7f,_,var nrc] ? nrc : null };
                    else
                    {
                        string[]? left=null;
                        try
                        {
                            await Task.Delay(Settle,token);
                            left=await Real(address,mask,token);
                        }
                        // What was sent must be written down, whatever stops the new read.
                        catch (Exception e) when (e is OperationCanceledException or IOException or GuardViolation or
                            InvalidOperationException or InvalidDataException) { failure=ExceptionDispatchInfo.Capture(e); }
                        result=result with { After=left, State=reply==null ? "unknown" : left==null ? "unread" :
                            left.Length==0 ? "cleared" : "returned" };
                    }
                }
            }
            results.Add(result);
            Cleared?.Invoke(result);
            int done=results.Count;
            Progress?.Invoke(new(done,modules.Length,(int)Math.Ceiling(elapsed.Elapsed.TotalSeconds*(modules.Length-done)/done)));
            failure?.Throw();
        }
    }

    private async Task<string[]?> Real(string address,byte mask,CancellationToken token)
    {
        var (available,rows)=await List(address,DtcList(mask),[],token);
        return available is not {} bits ? null : rows.Where(r=>Counts(decoder.Categories(r.Value,bits,false)))
            .Select(r=>r.Code).Distinct().ToArray();
    }

    private byte Mask(FaultCheck check)
    {
        byte mask=Convert.ToByte((string?)data.Get("vehicles",check.Profile)["dtc_mask"]??"FF",16);
        return mask==0 ? throw new InvalidDataException("Empty DTC status mask") : mask;
    }
}
