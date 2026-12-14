using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Z001Diag.Cli;
using Z001Diag.Protocols;
using Z001Diag.Core;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class StageTwoTests
{
    [Fact]
    public async Task E11RecoveryAndCancellation()
    {
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024");
        var local=IPAddress.Loopback;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var config=new Scenario(Announce:true,DelayMin:0,DelayMax:0,DisconnectAt:7);
        var server=new Server(new(local,TestPorts.Get(39158)),car,config);
        var running=server.RunAsync(lifetime.Token);
        string file=TraceName();
        try
        {
            using var trace=new TraceWriter(file,local,local,0xe80,"zeekr001-2024");
            await using var connection=new Connection(data,"zeekr001-2024",Z001Diag.Protocols.SelectedAdapter.Find(local),
                local,trace,trace.Reject,new(12,11.8m,60),TestPorts.Get(39158),delay:(_,ct)=>Task.Delay(100,ct));
            var token=lifetime.Token;
            await connection.Connect(token);
            var reader=new FaultReader(data,connection,true);
            Module[] modules=[new("BECM","0x1635","responded",true,false),new("CDD","0x1650","responded",true,false)];
            FaultCheck New()=>new(1,car.Vin,"zeekr001-2024",DateTime.UtcNow);
            var check=New();
            await reader.Scan(check,modules,token);
            Assert.Equal(2,server.Activations);
            Assert.Equal(2,check.Codes.Count);
            Assert.Equal("complete",check.State);
            var frames=new TraceFile(file).Records;
            Assert.Contains(frames,r=>(string?)r["uds"]=="7F1978");
            Assert.Single(frames,r=>(string?)r["uds"]=="1902FF" && (string?)r["ta"]=="0x1635");
            using var stop=new CancellationTokenSource();
            reader.Saved=_=>stop.Cancel();
            var partial=New();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.Scan(partial,modules,stop.Token));
            Assert.Equal("partial",partial.State);
            Assert.Single(partial.Modules);
            server.Configure(config with { LowVoltage=true });
            await connection.Refresh(token);
            Assert.True(connection.Stop);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>reader.Scan(New(),modules,token));
        }
        finally { lifetime.Cancel();await running; }
    }

    private static string TraceName()=>Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl");

    [Fact]
    public async Task E11AndE12Cli()
    {
        var root=Directory.CreateTempSubdirectory();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var config=new Scenario(Announce:true,DelayMin:0,DelayMax:0);
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024");
        var server=new Server(new(IPAddress.Loopback,TestPorts.Get(39155)),car,config);
        var running=server.RunAsync(lifetime.Token);
        async Task<JsonNode> Invoke(params string[] args)
        {
            using var output=new StringWriter();
            using var error=new StringWriter();
            int exit=await Commands.Run(["dtc","--json","--sessions",root.FullName,..args],output,error,lifetime.Token);
            Assert.True(exit==0,error.ToString());
            return JsonNode.Parse(output.ToString())!;
        }
        try
        {
            var a=await Invoke("--port",TestPorts.Get(39155).ToString(System.Globalization.CultureInfo.InvariantCulture),"--all","--trace",TraceName());
            Assert.Equal(124,a["codes"]!.AsArray().Count);
            Assert.Contains(a["codes"]!.AsArray(),c=>c!["Sae"]!.ToString()=="P0AA6-1C" && (bool)c["Permanent"]!);
            var requests=new TraceFile((string)a["trace"]!).Records.Where(r=>(string?)r["dir"]=="tx")
                .Select(r=>(string?)r["uds"]??"").Where(s=>s?.StartsWith("19")==true).ToArray();
            Assert.All(requests,s=>Assert.Contains(s,new[]{"1902FF","190A","1915"}));
            Assert.Equal(["1902FF","190A","1915"],requests[..3]);
            var d=await Invoke("--port",TestPorts.Get(39155).ToString(System.Globalization.CultureInfo.InvariantCulture),"--ecu","BECM","--details","P0AA6-1C","--trace",TraceName());
            var detail=d["details"]![0]!;
            Assert.Equal("16980",(string?)detail["Snapshots"]![0]!["Value"]);
            Assert.Equal("FFFFABCD",(string?)detail["Snapshots"]![4]!["Raw"]);
            Assert.Equal("7",(string?)detail["Extended"]![0]!["Value"]);
            server.Configure(config with { Changed=true });
            var b=await Invoke("--port",TestPorts.Get(39155).ToString(System.Globalization.CultureInfo.InvariantCulture),"--all","--trace",TraceName());
            var diff=await Invoke("--compare",a["session"]!.ToString(),b["session"]!.ToString());
            Assert.Equal("C10187",(string?)diff["Disappeared"]![0]!["Code"]);
            Assert.Equal("0A001C",(string?)diff["Appeared"]![0]!["Code"]);
            Assert.Equal(3,server.Activations);
            Assert.Equal(1,await Commands.Run(["dtc","--all","--details","bad"],TextWriter.Null,TextWriter.Null,lifetime.Token));
            Assert.Equal(1,await Commands.Run(["dtc","--ecu","BECM","--details","bad"],TextWriter.Null,TextWriter.Null,lifetime.Token));
        }
        finally { lifetime.Cancel();await running;root.Delete(true); }
    }

    private sealed class UnsupportedLists(bool failCurrent) : IDiagChannel
    {
        public List<byte> Requests { get; } = [];
        public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target, ReadRequest request, CancellationToken token)
        {
            Requests.Add(request.Uds[1]);
            byte[] raw = request.Uds[1] == 2 && !failCurrent ? [0x59, 2, 0xff] : [0x7f, 0x19, 0x31];
            return Task.FromResult<IReadOnlyList<DiagReply>>([new(target, raw)]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyParameterlessListsCacheOutOfRange(bool failCurrent)
    {
        var channel = new UnsupportedLists(failCurrent);
        var reader = new FaultReader(new Catalog(), channel);
        for (int id = 1; id <= 2; id++)
        {
            var check = new FaultCheck(id, "XXX001AW0RS000001", "zeekr001-2024", DateTime.UtcNow);
            await reader.Scan(check, [new("VGM","0x1001","responded",true,false)], TestContext.Current.CancellationToken);
            Assert.Equal(!failCurrent, Assert.Single(check.Modules).Complete);
        }
        Assert.Equal(new byte[] { 2, 10, 21, 2 }, channel.Requests);
    }

    [Fact]
    public async Task E11MasksSupportAndSelection()
    {
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024");
        var reader=new FaultReader(data,car,true);
        var token=TestContext.Current.CancellationToken;
        List<FaultResponse> replies=[];
        reader.Response=replies.Add;
        foreach (var id in new[]{1,2})
        {
            var check=new FaultCheck(id,car.Vin,"zeekr001-2024",DateTime.UtcNow);
            await reader.Scan(check,[new("VGM","0x1001","responded",true,false),
                new("BMS","0x1B61","responded",true,false),new("WAM","0x1015","no-response",false,false)],token);
            Assert.Equal(120,check.Codes.Count);
            Assert.Equal("complete",check.State);
        }
        Assert.Single(replies,r=>r.Request=="190A");
        Assert.All(replies,r=>Assert.Equal("0x1001",r.Address));
        Assert.Equal(5,replies.Count);
    }
}
