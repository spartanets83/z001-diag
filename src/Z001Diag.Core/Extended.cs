using Z001Diag.Protocols;

namespace Z001Diag.Core;

public sealed partial class Connection
{
    internal bool HasExtended(ushort target) => present is { IsCompleted:false } && extended.Contains(target);
    private volatile bool driving;
    public bool Moving => driving || Status.Speed > 0;
    private readonly SemaphoreSlim transition = new(1,1);
    private CancellationTokenSource? keepAlive;
    private Task? present;

    public async Task Driving(bool enabled)
    {
        driving = enabled;
        if (enabled) await EndExtended();
    }

    public async Task BeginExtended(ushort target, bool consent, bool confirmedPark, CancellationToken token)
    {
        await transition.WaitAsync(token);
        try
        {
            if (!consent || Moving || extended.Count != 0 || target is < 0x1000 or >= ReadOnlyGuard.Functional)
                throw new GuardViolation("SAFE-03");
            await Refresh(token);
            bool parked = Status is { Speed: 0, Park: true };
            if (Moving || Status.Park == false || !parked && !confirmedPark || Status.Volts < Safety.Stop)
                throw new GuardViolation("SAFE-03");
            var link = channel ?? throw new InvalidOperationException();
            var state = new OperationContext(true, Consent:true, ExtendedPurpose:true,
                StationaryInPark:parked ? true : null, ParkingConfirmed:confirmedPark);
            IReadOnlyList<DiagReply> result;
            try { result = await link.ExecuteAsync(target,ReadRequest.Session(true),RequestPriority.User,state,token); }
            catch (OperationCanceledException)
            {
                await link.ReadAsync(target,ReadRequest.Session(false),CancellationToken.None);
                throw;
            }
            if (result.FirstOrDefault()?.Bytes is not [0x50,3,..])
            {
                await link.ReadAsync(target,ReadRequest.Session(false),CancellationToken.None);
                throw new InvalidOperationException("SAFE-03");
            }
            extended.Add(target);
            keepAlive = new();
            present = Maintain(link,target,keepAlive.Token);
        }
        finally { transition.Release(); }
    }

    private async Task Maintain(DiagnosticChannel link, ushort target, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2),time);
        try
        {
            while (await timer.WaitForNextTickAsync(token) && !Moving)
            {
                var response = await link.ReadAsync(target,ReadRequest.TesterPresent(),token);
                if (response.FirstOrDefault()?.Bytes is not [0x7e,0,..]) { Notify(Step.Lost); return; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (Transport(ex,default) || ex is GuardViolation) { Notify(Step.Lost); }
    }

    public async Task EndExtended()
    {
        await transition.WaitAsync();
        try
        {
            keepAlive?.Cancel();
            if (present != null) await present;
            if (channel != null)
                foreach (ushort address in extended)
                {
                    var reply = await channel.ReadAsync(address,ReadRequest.Session(false),CancellationToken.None);
                    if (reply.FirstOrDefault()?.Bytes is not [0x50,1,..]) Notify(Step.Lost);
                }
        }
        finally
        {
            extended.Clear();
            keepAlive?.Dispose();
            keepAlive = null;
            present = null;
            transition.Release();
        }
    }
}
