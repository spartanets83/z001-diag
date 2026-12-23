using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Reports;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

// rc.10: clearing of faults, the only request of the program that changes something in the car.
[Collection("ExclusivePorts")]
public sealed class ClearingTests
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()=>[new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }

    private const string Profile="zeekr001-2024";
    private static readonly string[] Names=["CDD","IEM","MGM","CEM","BECM"];
    private static readonly OperationContext Clearing=new(true,Consent:true,StationaryInPark:true,Clearing:true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Address(Catalog data,string name)=>(string)data.Get("modules",name)["address"]!;

    // CDD: two codes in memory. IEM: one active code. MGM refuses. CEM accepts in the extended session only.
    private static (Catalog Data,Vehicle Car) Prepared()
    {
        var data=new Catalog();
        var codes=data.Get("models",Profile)["dtcs"]!;
        codes["CDD"]=new JsonArray("0A001C08","0A011C28");
        codes["IEM"]=new JsonArray("0A021C09");
        codes["MGM"]=new JsonArray("0A031C08");
        codes["CEM"]=new JsonArray("0A041C08");
        var car=new Vehicle(data,Profile);
        car.ClearAnswers["MGM"]=0x22;
        car.ClearAnswers["CEM"]=0x7f;
        return (data,car);
    }

    private sealed class Rig(Catalog data,Vehicle car,int port,double settle=0) : IAsyncDisposable
    {
        private readonly CancellationTokenSource lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private Task running=Task.CompletedTask;
        private TraceWriter trace=null!;
        public string File { get; }=Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl");
        public Server Server { get; private set; }=null!;
        public Connection Link { get; private set; }=null!;
        public FaultReader Reader { get; private set; }=null!;

        public async Task<FaultCheck> Start()
        {
            Server=new(new(IPAddress.Loopback,port),car,new(Announce:true,DelayMin:0,DelayMax:0));
            running=Server.RunAsync(lifetime.Token);
            trace=new(File,IPAddress.Loopback,IPAddress.Loopback,0xe80,Profile);
            Link=new(data,Profile,SelectedAdapter.Find(IPAddress.Loopback),IPAddress.Loopback,trace,trace.Reject,
                new(12,11.8m,60),Server.Port,delay:(_,ct)=>Task.Delay(100,ct));
            await Link.Connect(lifetime.Token);
            Reader=new(data,Link,true) { Settle=TimeSpan.FromSeconds(settle) };
            return await Check(1);
        }

        public async Task<FaultCheck> Check(int id)
        {
            var check=new FaultCheck(id,car.Vin,Profile,DateTime.UtcNow);
            await Reader.Scan(check,Names.Select(n=>new Module(n,Address(data,n),"responded",true,false)),lifetime.Token);
            await Reader.Snapshots(check,_=>{},lifetime.Token);
            return check;
        }

        public async ValueTask DisposeAsync()
        {
            await Link.DisposeAsync();
            trace.Dispose();
            await lifetime.CancelAsync();
            await running;
            // The audit repeats the guard on every frame that was sent.
            Assert.Empty(new TraceFile(File).Audit(data.Hazards));
            lifetime.Dispose();
        }
    }

    [Fact]
    public void OnlyTheExactRequestInItsOwnOperationPasses()
    {
        List<string> rejected=[];
        var guard=new ReadOnlyGuard([],rejected.Add);
        void Check(bool allowed,byte[] uds,OperationContext state,ushort target=0x1635)
        {
            var frame=DoipFrame.Addressed(0x8001,0xe80,target,uds).Encode();
            if (allowed) guard.Validate(frame,false,0xe80,state);
            else Assert.Throws<GuardViolation>(()=>guard.Validate(frame,false,0xe80,state));
        }
        byte[] all=[0x14,0xff,0xff,0xff];
        Check(true,all,Clearing);
        Check(true,all,Clearing with { StationaryInPark=null,ParkingConfirmed=true });
        Check(false,all,default);
        Check(false,all,new(true));
        Check(false,all,new(true,true,true,true,true));
        Check(false,all,Clearing with { Clearing=false });
        Check(false,all,Clearing with { Active=false });
        Check(false,all,Clearing with { Consent=false });
        Check(false,all,Clearing with { Research=true });
        Check(false,all,Clearing with { ExtendedPurpose=true });
        Check(false,all,Clearing with { Moving=true });
        Check(false,all,Clearing with { StationaryInPark=null });
        Check(false,all,Clearing with { StationaryInPark=false,ParkingConfirmed=true });
        Check(false,all,Clearing,ReadOnlyGuard.Functional);
        foreach (byte[] uds in new byte[][] { [0x14],[0x14,0xff],[0x14,0xff,0xff],[0x14,0xff,0xff,0xff,0],[0x14,0,0,0],[0x14,0xff,0xff,0xfe],
            [0x14,0x0a,0xa6,0x1c],[0x14,0xff,0xff,0x33] })
            Check(false,uds,Clearing);
        // The clearing operation opens no other write.
        for (int sid=0;sid<256;sid++)
            if (sid is not (0x10 or 0x14 or 0x19 or 0x22 or 0x24 or 0x3e))
                for (int size=1;size<6;size++)
                    Check(false,[(byte)sid,..Enumerable.Repeat((byte)0xff,size-1)],Clearing);
        foreach (byte session in new byte[] { 2,3,4,0x40,0x60 }) Check(false,[0x10,session],Clearing);
        Assert.NotEmpty(rejected);
    }

    [Fact]
    public void AnswerIsMatchedExactly()
    {
        var request=ReadRequest.ClearFaults();
        Assert.Equal("14FFFFFF",Convert.ToHexString(request.Uds));
        Assert.True(DiagnosticChannel.Matches(request.Uds,[0x54]));
        Assert.False(DiagnosticChannel.Matches(request.Uds,[0x54,0xff]));
        Assert.False(DiagnosticChannel.Matches(ReadRequest.DtcList().Uds,[0x54]));
    }

    [Fact]
    public async Task EveryModuleIsClearedOnceAndReadAgain()
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39128);
        var before=await rig.Start();
        Assert.All(Names,n=>Assert.True(FaultReader.Backed(before,Address(data,n)),n));
        var after=new FaultCheck(2,car.Vin,Profile,DateTime.UtcNow);
        List<ClearResult> saved=[];
        rig.Reader.Cleared=saved.Add;
        await rig.Reader.Clear(before,after,new[] { "CDD","IEM","MGM","CEM" }.Select(n=>Address(data,n)).ToArray(),true,Token);
        Assert.Equal(after.Clears!,saved);
        var results=after.Clears!.ToDictionary(c=>c.Module);
        Assert.Equal(("cleared",2,0),(results["CDD"].State,results["CDD"].Before.Length,results["CDD"].After!.Length));
        Assert.Equal(("returned","0A021C"),(results["IEM"].State,Assert.Single(results["IEM"].After!)));
        Assert.Equal(("refused",(byte?)0x22,false),(results["MGM"].State,results["MGM"].Nrc,results["MGM"].Accepted));
        Assert.Equal(("cleared",true),(results["CEM"].State,results["CEM"].Extended));
        Assert.Equal((1,1,1,2),(car.ClearRequests["CDD"],car.ClearRequests["IEM"],car.ClearRequests["MGM"],car.ClearRequests["CEM"]));
        Assert.DoesNotContain("BECM",car.ClearRequests.Keys);
        // The module that was not chosen keeps its codes; the first check keeps everything it had.
        after=await rig.Check(3);
        Assert.Empty(FaultReader.Stored(after,Address(data,"CDD")));
        Assert.Single(FaultReader.Stored(after,Address(data,"MGM")));
        Assert.Equal(FaultReader.Stored(before,Address(data,"BECM")).Length,FaultReader.Stored(after,Address(data,"BECM")).Length);
        Assert.Equal(2,FaultReader.Stored(before,Address(data,"CDD")).Length);
        // Nothing is left to clear, so nothing is sent.
        var again=new FaultCheck(4,car.Vin,Profile,DateTime.UtcNow);
        await rig.Reader.Clear(before,again,[Address(data,"CDD")],true,Token);
        Assert.Equal("empty",Assert.Single(again.Clears!).State);
        Assert.Equal(1,car.ClearRequests["CDD"]);
    }

    [Fact]
    public async Task CodeWithoutSavedSnapshotStopsClearing()
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39129);
        var before=await rig.Start();
        string cdd=Address(data,"CDD");
        before.Details.RemoveAll(d=>d.Address==cdd && d.Code=="0A011C");
        Assert.False(FaultReader.Backed(before,cdd));
        var after=new FaultCheck(2,car.Vin,Profile,DateTime.UtcNow);
        await rig.Reader.Clear(before,after,[cdd],true,Token);
        Assert.Equal("changed",Assert.Single(after.Clears!).State);
        // A code that appeared after the check has no snapshot either.
        data.Get("models",Profile)["dtcs"]!["IEM"]!.AsArray().Add("0A051C08");
        await rig.Reader.Clear(before,after,[Address(data,"IEM")],true,Token);
        Assert.Equal("changed",after.Clears![1].State);
        Assert.Empty(car.ClearRequests);
    }

    [Fact]
    public async Task LostConnectionIsNotRepeated()
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39130,settle:1);
        var before=await rig.Start();
        int sent=0;
        // The request reaches the car and the connection breaks before the answer.
        rig.Server.Received=(_,uds)=>
        {
            if (uds[0]!=0x14) return;
            Interlocked.Increment(ref sent);
            throw new IOException();
        };
        var after=new FaultCheck(2,car.Vin,Profile,DateTime.UtcNow);
        await rig.Reader.Clear(before,after,[Address(data,"CDD")],true,Token);
        var result=Assert.Single(after.Clears!);
        Assert.Equal(("unknown",2,2),(result.State,result.Before.Length,result.After!.Length));
        Assert.Equal(1,sent);
        Assert.Equal(2,rig.Server.Activations);
    }

    [Fact]
    public async Task CancellationAfterSendingKeepsTheResult()
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39136);
        var before=await rig.Start();
        using var stop=new CancellationTokenSource();
        rig.Server.Received=(_,uds)=> { if (uds[0]==0x14) stop.Cancel(); };
        var after=new FaultCheck(2,car.Vin,Profile,DateTime.UtcNow);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>
            rig.Reader.Clear(before,after,[Address(data,"CDD"),Address(data,"IEM")],true,stop.Token));
        var result=Assert.Single(after.Clears!);
        Assert.Equal(("unread","CDD",true),(result.State,result.Module,result.After==null));
        Assert.Equal(1,car.ClearRequests["CDD"]);
        Assert.DoesNotContain("IEM",car.ClearRequests.Keys);
    }

    [Fact]
    public async Task ConditionsAreCheckedBeforeSending()
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39137);
        await rig.Start();
        await Assert.ThrowsAsync<GuardViolation>(()=>rig.Link.ClearFaults(0x1650,false,true,Token));
        // The car does not report P, so without the tick of the user nothing is sent.
        Assert.Null(rig.Link.Status.Park);
        await Assert.ThrowsAsync<GuardViolation>(()=>rig.Link.ClearFaults(0x1650,true,false,Token));
        await Assert.ThrowsAsync<GuardViolation>(()=>rig.Link.ClearFaults(ReadOnlyGuard.Functional,true,true,Token));
        rig.Server.Configure(new(Announce:true,DelayMin:0,DelayMax:0,LowVoltage:true));
        var error=await Record.ExceptionAsync(()=>rig.Link.ClearFaults(0x1650,true,true,Token));
        Assert.True(error is GuardViolation or InvalidOperationException,error?.ToString());
        Assert.Empty(car.ClearRequests);
    }

    [Theory]
    [InlineData("2000","1")]
    [InlineData("0000","0")]
    public async Task MovingCarIsNotTouched(string speed,string gear)
    {
        var (data,car)=Prepared();
        await using var rig=new Rig(data,car,39138);
        await rig.Start();
        var vddm=data.Get("models",Profile)["by_module"]!["VDDM"]!.AsObject();
        vddm["E36E"]=speed;
        if (gear=="0") vddm.Remove("E36E");
        var error=await Record.ExceptionAsync(()=>rig.Link.ClearFaults(0x1650,true,true,Token));
        Assert.True(error is GuardViolation or InvalidOperationException,error?.ToString());
        Assert.Empty(car.ClearRequests);
    }

    [AvaloniaFact]
    public async Task WindowClearsOnlyWhatWasChosen()
    {
        var root=Directory.CreateTempSubdirectory();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(Token);
        var vm=new Workspace(new(root.FullName,Path.Combine(root.FullName,"sessions"),true),39139);
        var codes=vm.Data.Get("models",Profile)["dtcs"]!;
        codes["CDD"]=new JsonArray("0A001C08","0A011C28");
        // A short list is enough here; the snapshots of 100 codes are read in E11.
        vm.Data.Get("scenario","VGM")["codes"]=new JsonArray();
        var car=new Vehicle(vm.Data,Profile);
        var server=new Server(new(IPAddress.Loopback,39139),car,new(Announce:true,DelayMin:0,DelayMax:0));
        var running=server.RunAsync(lifetime.Token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),automatic:false) { Width=1280,Height=720 };
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            Assert.False(vm.CanClear);
            Assert.Null(window.ClearDialog());
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online,vm.Warning);
            await vm.ScanCommand.ExecuteAsync(true);
            Assert.Equal("complete",vm.Check?.State);
            Assert.True(vm.CanClear);
            window.Navigate(3);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(),b=>b.Content as string==vm.Text("clearFaults"));
            var before=vm.Check!;
            int checks=vm.Checks.Count;
            string cdd=Address(vm.Data,"CDD"), becm=Address(vm.Data,"BECM");
            var dialog=window.ClearDialog()!;
            dialog.UpdateLayout();
            CheckBox Box(string name)=>dialog.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name==name);
            var start=dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ClearStart");
            Assert.False(start.IsEnabled);
            // Active codes stay unchosen by default, codes in memory are chosen.
            Assert.True(Box("Clear"+cdd).IsChecked);
            Assert.False(Box("Clear"+becm).IsChecked);
            Box("ClearConsent").IsChecked=true;
            Assert.True(start.IsEnabled);
            foreach (var box in dialog.GetVisualDescendants().OfType<CheckBox>().Where(b=>b.Name is not "ClearConsent" && b.Name!="Clear"+cdd))
                box.IsChecked=false;
            dialog.UpdateLayout();
            Shot(dialog,"clear-dialog");
            start.Command!.Execute(null);
            if (vm.ClearCommand.ExecutionTask is {} work) await work;
            Assert.Equal("",vm.Warning);
            Assert.Equal(["CDD"],car.ClearRequests.Keys);
            Assert.NotSame(before,vm.Check);
            Assert.Equal(checks+1,vm.Checks.Count);
            Assert.Equal("cleared",Assert.Single(vm.Check!.Clears!).State);
            Assert.Equal("complete",vm.Check.State);
            // SEA modules list a cleared code as "test not completed": the comparison shows it as a changed one.
            Assert.Equal(2,vm.Difference!.Changed.Count);
            Assert.Empty(vm.Difference.Appeared);
            Assert.Empty(FaultReader.Stored(vm.Check,cdd));
            Assert.Equal(0,vm.Modules.Single(m=>m.Address==cdd).Errors);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(),b=>b.Content as string==vm.Text("clearDetails"));
            Shot(window,"clear-after");
            var results=window.ClearResults(vm.Check);
            results.UpdateLayout();
            Shot(results,"clear-results");
            Assert.Contains(results.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text?.Contains(vm.Text("clearState_cleared"),StringComparison.Ordinal)==true);
            results.Close();
            // A cancelled consent, an empty choice: nothing happens.
            await vm.ClearCommand.ExecuteAsync(new([becm],false));
            await vm.ClearCommand.ExecuteAsync(new([],true));
            Assert.Equal(["CDD"],car.ClearRequests.Keys);
            // The saved session holds both checks, the snapshots of the first one, the result, and survives export and import.
            var id=vm.Session!.Id;
            var trace=vm.TracePath!;
            await vm.DisconnectCommand.ExecuteAsync(null);
            Assert.Empty(new TraceFile(trace).Audit(vm.Data.Hazards));
            if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(trace,Path.Combine(traces,$"{id}.jsonl"));
            using var db=vm.Library.Open(id);
            var stored=CheckStorage.Load(db);
            Assert.Equal(["cleared"],stored[0].Clears!.Select(c=>c.State));
            Assert.Null(stored[1].Clears);
            Assert.True(FaultReader.Backed(stored[1],cdd));
            var view=new SessionProjection(db,vm.Data,true,Disclosure.Full,MediaLogs.Confirmed,new TraceFile(vm.Library.Trace(id)));
            // Both reports name what was cleared: a clean list right after clearing says nothing about the car.
            string report=new Report(view.Data,vm.Data,true).Html(), purchase=Report.Purchase(view.Data,vm.Data,true,vm.Alerts).Html();
            var russian=JsonNode.Parse(await System.IO.File.ReadAllTextAsync(Path.Combine(Root(),"src","Z001Diag.Reports","ReportText.json"),Token))!;
            foreach (string key in new[] { "clearedNote","clear_cleared" }) Assert.Contains((string)russian[key]![0]!,report);
            Assert.Contains((string)russian["concernCleared"]![0]!,purchase);
            using var zip=new MemoryStream();
            view.Export(zip,"zip",db,vm.Data);
            zip.Position=0;
            var copy=SessionImport.Read(zip,vm.Library,vm.Data,Token);
            using var imported=vm.Library.Open(copy);
            Assert.Equal(JsonSerializer.Serialize(view.Data.Checks.MaxBy(c=>c.At)!.Clears),
                JsonSerializer.Serialize(CheckStorage.Load(imported).MaxBy(c=>c.At)!.Clears));
        }
        finally { window.Close(); lifetime.Cancel(); await running; root.Delete(true); }
    }

    private static string Root()
    {
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        while (!System.IO.File.Exists(Path.Combine(folder!.FullName,"Z001Diag.slnx"))) folder=folder.Parent;
        return folder.FullName;
    }

    [Fact]
    public void OneMethodSendsTheRequest()
    {
        // SAFE-12: the request is built for sending in Connection.ClearFaults only; FromTrace reads saved traces.
        var users=Directory.EnumerateFiles(Path.Combine(Root(),"src"),"*.cs",SearchOption.AllDirectories)
            .Where(f=>!f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",StringComparison.Ordinal))
            .SelectMany(f=>System.IO.File.ReadLines(f).Where(l=>l.Contains("ClearFaults(",StringComparison.Ordinal) && !l.TrimStart().StartsWith("//",StringComparison.Ordinal))
                .Select(l=>(File:Path.GetFileName(f),Line:l.Trim()))).ToArray();
        Assert.Equal(["Clearing.cs","DoipFrame.cs"],users.Select(u=>u.File).Distinct().Order());
        Assert.Single(users,u=>u.Line.Contains("ReadRequest.ClearFaults()",StringComparison.Ordinal));
        Assert.DoesNotContain(users,u=>u.File=="Commands.cs");
    }

    private static void Shot(Window window,string name)
    {
        if (Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is not {} folder) return;
        using var frame=window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(Directory.CreateDirectory(folder).FullName,name+".png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
