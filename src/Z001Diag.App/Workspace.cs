using System.Globalization;
using System.Net;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;
using Event = Z001Diag.Storage.Event;

namespace Z001Diag.App;

public sealed class Preferences
{
    public string[] Custom { get; set; } = [];
    public bool Accepted { get; set; }
    public bool Russian { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    public int Theme { get; set; }
    public int? Idle { get; set; }
    public string? AdbPath {get;set;}
    public bool AdbEnabled {get;set;}
    public string? Tester { get; set; }
    public string? Folder { get; set; }
}

public sealed partial class Workspace : ObservableObject, IAsyncDisposable
{
    public Preferences Settings { get; }
    public Locations Paths { get; private set; }
    public Catalog Data { get; }
    public AppLog Log { get; }
    public List<string> History { get; } = [];
    public byte? Refusal { get; private set; }
    public string Warning { get; set; } = "";
    internal string Simulation="rest";
    public string Model { get; set; } = "zeekr001-2024";
    public string? Profile { get; set; }
    public Card? Card { get; set; }
    public string Manual { get; set; } = "";
    public Session? Session { get; private set; }
    public Library Library => new(Paths.Sessions);
    public Connection? Link { get; private set; }
    public bool Demo { get; private set; }
    public bool Online => Link?.Connected == true;
    public bool Reveal { get; set; }
    public bool Raw { get; set; }
    public string Vin => Link?.Vin ?? Passport?.Vin ?? "";
    public string DisplayVin => Vin.Length == 0 ? "—" : Reveal ? Vin : AppLog.Mask(Vin);
    public Safety Safety { get; private set; }
    public string? TracePath { get; private set; }
    public string? SavedState { get; private set; }
    public Passport? Passport { get; private set; }
    public List<Module> Modules { get; private set; } = [];
    public List<Field> Fields { get; private set; } = [];
    public event Action? Changed;
    private TraceWriter? trace;
    private CancellationTokenSource? simulator;
    private Task? running;
    private DateTime retry;
    public bool Working { get; private set; }
    public string Operation { get; private set; } = "ready";
    public ProgressInfo? Progress { get; private set; }
    private readonly Dictionary<string,string> ru = Resource("ru"), en = Resource("en");
    private static Dictionary<string,string> Resource(string name)
    {
        using var stream = typeof(Workspace).Assembly.GetManifestResourceStream($"Z001Diag.App.Strings.{name}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
    }
    public string Text(string key) => TransportMessage.Text(key, Settings.Russian) ?? (Settings.Russian ? ru : en).GetValueOrDefault(key, "—");

    internal int? SimulatorPort {get;set;}
    private FaultReader? reader;
    public FaultCheck? Check { get; internal set; }
    public FaultDiff? Difference { get; private set; }
    public List<FaultCheck> Checks { get; private set; }=[];
    public DtcNotes Notes => new(Paths);
    public bool HasFaults => Check!=null;

    public Workspace(Locations paths,int? simulatorPort=null)
    {
        SimulatorPort=simulatorPort;
        Settings = paths.Load<Preferences>(() => Warning = "invalid");
        StopAdb();
        Paths = paths;
        Log = new(paths.Config);
        Log.Write(Event.Started);
        Data = new(Path.Combine(paths.Config,"data"), _ => Warning = "invalid");
        Safety = Safety.From(Data, Settings.Idle, () => Warning = "unsafe");
        if (Settings.Theme is < 0 or > 2) { Warning = "invalid"; Settings.Theme = 0; }
        try { if (!paths.Portable && Settings.Folder != null) Paths = Locations.Resolve(Settings.Folder); }
        catch (Exception e) when (e is ArgumentException or IOException) { Warning = "invalid"; Settings.Folder = null; }
    }
    public void Save()
    {
        Safety = Safety.From(Data,Settings.Idle,()=>Warning="unsafe");
        if (Settings.Tester != null && !ValidTester(Settings.Tester))
        {
            Settings.Tester = null;
            Warning = "badTester";
        }
        Link?.UpdateSafety(Safety);
        Settings.Idle = Safety.Idle;
        if (!Paths.Portable && !Working && Link == null) Paths = Locations.Resolve(Settings.Folder);
        Paths.Save(Settings);
        Changed?.Invoke();
    }
    [RelayCommand]
    private void Accept() { Settings.Accepted = true; Save(); }

    private static bool ValidTester(string value)
    {
        try { return Connection.Hex(value) is >= 0xe00 and <= 0xfff; }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException) { return false; }
    }

    public void Error(Exception error)
    {
        Log.Write(Event.Failed,error);
        Refusal = (error as RoutingRefused)?.Code;
        var cause = TransportMessage.Cause(error)?.ToString();
        if (cause != null && History.LastOrDefault() != cause) History.Add(cause);
        Warning = cause ?? error switch
        {
            GuardViolation { Message: "Moving" } => "driveWarning",
            RoutingRefused { Code: 1 or 3 } => "Busy",
            InvalidOperationException { Message: "SpeedLost" or "Stopped" or "Changed" or LivePoll.Absent or LivePoll.NoAnswer } => error.Message,
            IOException { Message: "Failed" } => "Failed",
            _ => "failed"
        };
        Changed?.Invoke();
    }
    private TaskCompletionSource<bool>? parked;
    public bool WaitingForPark=>parked!=null;
    public void ContinueParked()=>parked?.TrySetResult(true);

    private async Task<bool> AskPark(CancellationToken token)
    {
        var confirmation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        parked=confirmation;
        try
        {
            Warning=nameof(Step.SpeedLost);
            Changed?.Invoke();
            return await confirmation.Task.WaitAsync(token);
        }
        finally
        {
            parked=null;
            if(Warning==nameof(Step.SpeedLost)) Warning="";
            Changed?.Invoke();
        }
    }

    private void StepChanged(Step step)
    {
        History.Add(step.ToString());
        if (step is Step.Udp or Step.Tcp or Step.Retrying or Step.Lost or Step.Activated)
            Changed?.Invoke();
        if (step==Step.Moving && Monitor!=null) { Warning="driveWarning"; return; }
        if (step is Step.Stopped or Step.Low or Step.Busy or Step.Moving or Step.Failed) Warning = step.ToString();
        if (step is Step.Busy or Step.Lost) retry = DateTime.UtcNow.AddSeconds(5);
    }

    // Stage 7: the built-in demo is gone from the program. The simulator connection stays for automated tests
    // and for development with Z001_DEMO=1.
    internal static bool AllowDemo = Environment.GetEnvironmentVariable("Z001_DEMO") == "1";

    [RelayCommand]
    private async Task ConnectAsync(bool demo)
    {
        if (!Settings.Accepted || Working || Link != null || demo && !AllowDemo) return;
        if (DateTime.UtcNow < retry) { Warning = "Busy"; Changed?.Invoke(); return; }
        Working = true;
        Operation = "busy";
        Media=null;
        Demo = demo;
        Opened=null; Plan=null; Surveys.Clear(); CorrelationResult=null;
        Record=null; Trend=[]; BatteryDifference=null; ChargeId=Guid.Empty;
        Battery=null; Assessment=null; Chemistry=null; Points=[]; Charge=null; Plate=null;
        Drive=false; Exported=null; PageOffset=0; Updates.Clear();
        if (Warning is not ("invalid" or "unsafe")) Warning = "";
        Refusal = null;
        History.Clear();
        Check=null; Checks=[]; Difference=null;
        SavedState = null; Modules = []; Fields = []; Passport = null; Reveal = false;
        Changed?.Invoke();
        try
        {
            var adapter = demo ? SelectedAdapter.Find(IPAddress.Loopback) : Card?.Adapter ?? throw new InvalidOperationException();
            IPAddress? ip = demo ? IPAddress.Loopback : string.IsNullOrWhiteSpace(Manual) ? null : IPAddress.Parse(Manual);
            string profile = Profile ?? (demo ? Model : "sea");
            if (demo)
            {
                simulator = new();
                var car=new Vehicle(Data,Model){Timeline=new Timeline(Data,"parked")};
                car.Charge=new Charging(Data,Simulation,car.Groups);
                var server = new Server(new(IPAddress.Loopback,SimulatorPort??13400),car,
                    new(DelayMin:0,DelayMax:0));
                running = server.RunAsync(simulator.Token);
                SimulatorPort=server.Port;
                if (running.IsCompleted) await running;
            }
            operationId = 0; Changes = null;
            Session = Library.Create(profile,demo);
            TracePath = Library.Trace(Session.Id);
            var settings = Data.Get("vehicles",profile)["doip"]!;
            string tester = Settings.Tester ?? (string)settings["tester_address"]!["value"]!;
            if (!ValidTester(tester)) throw new InvalidDataException();
            trace = new(TracePath,adapter.Address,ip ?? IPAddress.Parse((string)settings["gateway_ips"]![0]!["ip"]!),
                Connection.Hex(tester),profile,demo);
            Link = new(Data,profile,adapter,ip,trace,trace.Reject,Safety,port:IPAddress.IsLoopback(adapter.Address)?SimulatorPort:null,tester:Connection.Hex(tester)) { Notify = StepChanged, RequestParkConfirmation=AskPark, Fault = f => History.Add(f.ToString()) };
            await Link.Connect(CancellationToken.None);
            Session.Identify(Link.Vin,profile);
            var activeSession=Session;
            Link.Identified+=vin=>activeSession.Identify(vin,profile);
            reader=new(Data,Link,demo || IPAddress.IsLoopback(adapter.Address));
            Log.Write(Event.Connected,identifier:Link.Vin);
        }
        catch (Exception e) { await CloseConnection(); Error(e); }
        finally { Finish(); }
    }

    private void Finish()
    {
        Working = false; Operation = "ready"; Progress = null;
        Link?.Touch();
        Changed?.Invoke();
    }

    private int operationId;
    public List<Change>? Changes { get; private set; }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(bool full, CancellationToken token)
    {
        if (Working || Link == null || Session == null) return;
        Working = true;
        Operation = full ? "full" : "scan";
        Warning = "";
        var db = Session;
        Passport = null;
        Changes = null;
        int position = 0;
        int op = ++operationId;
        var last = Environment.TickCount64;
        Inspection? inspection=null;
        Difference=null;
        if (full) Check=null;
        inspection = new Inspection(Data, Link, Link.Vin, Link.Gateway, Profile)
        {
            Reader=reader,
            ReadSnapshots=full,
            SaveDetails=detail=>db.SaveDetails(inspection!.Check!.Id,detail.Address,detail.Code,detail),
            BeginCheck=(vin,profile)=>
            {
                int id=db.BeginCheck(vin,profile);
                CheckStorage.Attach(db,reader!,id,()=>inspection!.Check!);
                return id;
            },
            EndCheck=check=>
            {
                Check=check;
                db.SaveCheck(check.Id,check,check.State);
            },
            SaveModule = m => db.Module(m.Address,m),
            SaveField = f => db.Reading(op,++position,f.Address,f.Did,Convert.FromHexString(f.Raw),f),
            Progress = value =>
            {
                Progress = value;
                if (Environment.TickCount64 - last < 500) return;
                last = Environment.TickCount64;
                Changed?.Invoke();
            }
        };

        Modules = inspection.Modules;
        Fields = inspection.Fields;
        Changed?.Invoke();
        try
        {
            if(full && SelectedDevice>=0 && AdbWork==null) _=ReadMedia();
            Passport = await inspection.Run(full, token);
            db.Identify(Passport.Vin,Passport.Profile);
            db.Passport(Passport);
            if (full)
            {
                ReloadChecks();
                await CaptureBattery(token);
                RefreshAlerts();
            }
            if (Passport.Profile == "sea") Warning = "warningProfile";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Warning = "cancelled"; }
        catch (Exception e)
        {
            Error(e);
            if (!Online) await CloseConnection();
        }
        finally { Finish(); }
    }

    internal void RemoveSession(Guid id)
    {
        if(Session?.Id==id || Working)return;
        Library.Delete(id);
        Changes=null;
        BatteryDifference=null;
        Difference=null;
        if(Opened==id)
        {
            Opened=null;Passport=null;Fields=[];Modules=[];SavedState=null;TracePath=null;
            Check=null;Checks=[];Record=null;Trend=[];Battery=null;Assessment=null;
            Charge=null;Points=[];ChargeId=Guid.Empty;Plate=null;Media=null;Demo=false;
        }
        else if((Session?.Id??Opened) is {} current)
        {
            using var active=Library.Open(current);
            ReloadHistory(active.Header());
            ReloadChecks();
        }
    }

    public void Open(Guid id, bool compare)
    {
        try
        {
            using var db = Library.Open(id);
            var passport = db.Passport<Passport>();
            var modules = db.Modules<Module>();
            var fields = db.Readings<Field>().AsEnumerable().Reverse().DistinctBy(f=>(f.Address,f.Did)).ToList();
            if (modules.Any(m => m.Name == null || m.Address == null || m.Status is not ("responded" or "no-response" or "not-equipped" or "unknown"))
                || fields.Any(f => f.Raw == null || f.Value == null || f.Did == null || f.Address == null)
                || passport != null && (passport.Vin == null || passport.Reasons == null || passport.Model == null))
                throw new InvalidDataException();
            if (compare)
            {
                Changes=null;
                Difference=null;
                BatteryDifference=null;
                var activeId=Session?.Id??Opened;
                if(activeId==null || activeId==id){Warning="different";return;}
                using var active=Library.Open(activeId.Value);
                var left=db.Header();
                var right=active.Header();
                if(left.Demo!=right.Demo || left.Profile!=right.Profile || !FaultCheck.SameVehicle(left.Vin,right.Vin))
                {Warning="different";return;}
                var prior=db.LatestEnergy<EnergyRecord>();
                if(Compatible(prior,Record,BatterySerial(db),BatterySerial(active)))
                    BatteryDifference=(prior!.ToWear(),Record!.ToWear());
                var before=CheckStorage.Load(db).FirstOrDefault();
                if (Check!=null && before!=null && FaultCheck.SameVehicle(before.Vin,Check.Vin))
                    Difference=FaultCheck.Compare(before,Check);
                if (Passport!=null && passport!=null && FaultCheck.SameVehicle(Passport.Vin,passport.Vin))
                    Changes=Inspection.Compare(Data,passport,Passport,modules,Modules,fields,Fields).ToList();
                Warning=Changes==null && Difference==null && BatteryDifference==null?"different":"";
                return;
            }
            if (Link != null) return;
            var header = db.Header();
            if (header.State is not ("complete" or "interrupted" or "partial")) throw new InvalidDataException();
            Opened=id; PageOffset=0; BatteryDifference=null;
            Plan=null; Surveys.Clear(); CorrelationResult=null; Exported=null; Updates.Clear();
            SavedState = header.State; Warning = "";
            Check=CheckStorage.Load(db).FirstOrDefault();
            Difference=null;
            ReloadChecks();
            Passport = passport; Modules = modules; Fields = fields; Demo = header.Demo;
            StopAdb();
            Media=db.LatestMultimedia<MediaSnapshot>();
            RestoreEnergy(db,header);
            Reveal = false; Changes = null;
            TracePath = Library.Trace(id);
            RefreshAlerts();
        }
        catch (Exception error) { Log.Write(Event.FileError,error); Warning = "invalid"; }
        finally { Changed?.Invoke(); }
    }

    private void ReloadChecks() => Checks=Check==null?[]:
        CheckStorage.History(Library,Check.Vin,Check.Profile,Demo,e=>Log.Write(Event.FileError,e));

    [RelayCommand]
    private void Previous()
    {
        if (Check==null) return;
        ReloadChecks();
        var before=Checks.FirstOrDefault(x=>x.At<Check.At);
        Difference=null;
        if (before==null) Warning="noPrevious";
        else { Warning=""; Difference=FaultCheck.Compare(before,Check); }
        Changed?.Invoke();
    }

    [RelayCommand(IncludeCancelCommand=true)]
    private async Task DetailAsync(Fault fault,CancellationToken token)
    {
        if (Working || reader==null || Session==null || Check==null || !Check.Codes.Contains(fault)) return;
        Working=true; Warning=""; Operation="details";
        Changed?.Invoke();
        try
        {
            var detail=await reader.Details(fault.Address,fault.Code,token);
            Session.SaveDetails(Check.Id,fault.Address,fault.Code,detail);
            Check.Details.RemoveAll(x=>x.Address==fault.Address && x.Code==fault.Code);
            Check.Details.Add(detail);
        }
        catch (OperationCanceledException) when(token.IsCancellationRequested) { Warning="cancelled"; }
        catch (Exception e) { Error(e); if (!Online) await CloseConnection(); }
        finally { Finish(); }
    }

    public async Task Tick()
    {
        if (Working || Link == null) return;
        if (Link.Idle) { StepChanged(Step.Idle); await DisconnectAsync(); return; }
        Working = true;
        var previous = Link.Status;
        try
        {
            await Link.Refresh(CancellationToken.None);
        }
        catch (Exception e) { Error(e); await CloseConnection(); }
        finally { Working = false; if (Link == null || Link.Status != previous) Changed?.Invoke(); }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await StopWork();
        await CloseConnection();
        Changed?.Invoke();
    }

    private async Task CloseConnection()
    {
        StopAdb();
        if (Link != null) await Link.DisposeAsync();
        Link = null; reader=null;
        trace?.Dispose(); trace = null;
        Demo = false; Reveal = false;
        if (Session != null)
        {
            SavedState = Passport?.Complete == true ? "complete" : "partial";
            Session.Finish(SavedState);
            Opened=Session.Id;
        }
        Session?.Dispose(); Session = null;
        if (simulator != null)
        {
            simulator.Cancel();
            if (running is { IsFaulted:false }) await running;
            simulator.Dispose();
            simulator = null;
        }
        Log.Write(Event.Closed);
    }
    private async Task StopWork()
    {
        BatteryCommand.Cancel();
        if (BatteryCommand.ExecutionTask is {} battery) await battery;
        RecordChargeCommand.Cancel();
        if (RecordChargeCommand.ExecutionTask is {} charge) await charge;
        ResearchCommand.Cancel();
        if (ResearchCommand.ExecutionTask is { } research) await research;
        ObserveCommand.Cancel();
        if (ObserveCommand.ExecutionTask is { } observe) await observe;
        ClearCommand.Cancel();
        if (ClearCommand.ExecutionTask is { } clear) await clear;
        DetailCommand.Cancel();
        if (DetailCommand.ExecutionTask is { } detail) await detail;
        ScanCommand.Cancel();
        if (ScanCommand.ExecutionTask is { } scan) await scan;
        if (ConnectCommand.ExecutionTask is { } connect) await connect;
        while (Working) await Task.Delay(20);
    }

    public async ValueTask DisposeAsync()
    {
        await StopWork();
        await CloseConnection();
        Log.Dispose();
    }
}
