using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Cli;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class StageOneTests
{
    private static string TraceName() => Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")
        ?? Path.GetTempPath(),Guid.NewGuid()+".jsonl");

    [Fact]
    public void LateNrcPreservesReadingOrderAfterReopen()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var library = new Library(dir.FullName);
            var first = new Field("0x1E2B", "F18B", "", "", DateTime.UtcNow, "experimental", Missing: true);
            var second = first with { Did = "F18C", Missing = false, Raw = "41", Value = "A" };
            var marked = first with { AmbiguousNrc = 0x31 };
            Guid id;
            using (var session = library.Create("zeekr001-2024", true))
            {
                id = session.Id;
                session.Reading(1, 1, first.Address, first.Did, [], first);
                session.Reading(1, 2, second.Address, second.Did, [0x41], second);
                session.Reading(1, 2, marked.Address, marked.Did, [], marked);
            }
            using var reopened = library.Open(id);
            Assert.Equal(new[] { marked, second }, reopened.Readings<Field>());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PeriodicLateRepliesDuringFullIdentification()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = new Catalog();
        var car = new Vehicle(data,"zeekr001-2024");
        var server = new Server(new(IPAddress.Loopback,39173),car,new(Announce:true,DelayMin:0,DelayMax:0,LateEvery:311));
        var running = server.RunAsync(lifetime.Token);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path=TraceName();
            using var output=new StringWriter();
            using var error=new StringWriter();
            int exit=await Commands.Run(["identify","--port",server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),"--trace",path,"--sessions",dir.FullName,"--json"],
                output,error,lifetime.Token);
            Assert.True(exit==0,error.ToString());
            var result=JsonNode.Parse(output.ToString())!;
            var fields=result["fields"]!.Deserialize<Field[]>()!;
            var mileage=fields.Where(f=>f.Did=="DD01" && f.Address!="0x1001").ToArray();
            Assert.Equal(31,mileage.Length);
            Assert.All(mileage,f=>Assert.Contains(data.Get("signals","odometer")["modules"]!.AsArray(),
                m=>m!.ToString()==f.Address[2..]));
            Assert.Equal(3531,fields.Length-mileage.Length);
            Assert.Equal(fields.Length,fields.DistinctBy(x=>(x.Address,x.Did)).Count());
            Assert.Contains(fields,f=>f.Missing);
            Assert.Equal(1,server.Activations);
            foreach (var field in fields.Where(f=>!f.Missing))
            {
                var request=ReadRequest.Identifiers(Connection.Hex(field.Did));
                var reply=Assert.Single(car.Respond(Connection.Hex(field.Address),request.Uds.ToArray()));
                if (reply.Bytes is [0x7f,_,var nrc]) Assert.Equal(nrc,field.Nrc);
                else Assert.Equal(Convert.ToHexString(reply.Bytes[3..]),field.Raw);
            }
            var trace=new TraceFile(path);
            Assert.Contains(trace.Records,r=>(string?)r["note"]=="late response");
            Assert.Empty(trace.Audit(data.Hazards));
            using var db=new Library(dir.FullName).Open(result["session"]!.GetValue<Guid>());
            Assert.Equal(fields,db.Readings<Field>());
        }
        finally { lifetime.Cancel();await running;dir.Delete(true); }
    }

    [Fact]
    public async Task E08InterruptedSearchResumesAtUnfinishedModule()
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data=new Catalog();
        var server=new Server(new(IPAddress.Loopback,39174),new(data,"zeekr001-2024"),
            new(Announce:true,DelayMin:0,DelayMax:0,DisconnectAt:22));
        var running=server.RunAsync(lifetime.Token);
        try
        {
            var path=TraceName();
            using var log=new TraceWriter(path,IPAddress.Loopback,IPAddress.Loopback,0xe80,"sea");
            await using var connection=new Connection(data,"sea",SelectedAdapter.Find(IPAddress.Loopback),
                IPAddress.Loopback,log,log.Reject,new(12,11.8m,60),server.Port);
            await connection.Connect(lifetime.Token);
            List<string> saved=[];
            var scan=new Inspection(data,connection,connection.Vin,connection.Gateway){ SaveModule=m=>saved.Add(m.Address) };
            var result=await scan.Run(false,lifetime.Token);
            Assert.Equal(56,result.Blocks);
            Assert.Equal(2,server.Activations);
            Assert.Equal(saved.Count,saved.Distinct().Count());
            Assert.Equal("16980",result.Odometer);
            Assert.Empty(new TraceFile(path).Audit(data.Hazards));
        }
        finally {lifetime.Cancel();await running;}
    }

    [Fact]
    public async Task CrashLeavesCommittedReadings()
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(25));
        var token=lifetime.Token;
        var folder=Directory.CreateTempSubdirectory();
        var data=new Catalog();
        var server=new Server(new(IPAddress.Loopback,39175),new(data,"zeekr001-2024"),new(Announce:true,DelayMin:0,DelayMax:0));
        var running=server.RunAsync(token);
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Z001Diag.slnx"))) root=root.Parent!;
        string exe=Path.Combine(root.FullName,"src/Z001Diag.Cli/bin/Debug/net10.0/Z001Diag.Cli")+(OperatingSystem.IsWindows()?".exe":"");
        var start=new ProcessStartInfo(exe) {UseShellExecute=false,ArgumentList={"identify","--sessions",folder.FullName,"--port",server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        using var process=Process.Start(start)!;
        try
        {
            var library=new Library(folder.FullName);
            Guid id;
            int count;
            while (true)
            {
                await Task.Delay(100,token);
                if (library.List(_=>{}).FirstOrDefault() is not { } entry) continue;
                id=entry.Id;
                using var session=library.Open(id);
                count=session.Readings<Field>().Count;
                if (count>=5) break;
            }
            process.Kill();
            await process.WaitForExitAsync(token);
            using var recovered=library.Open(id);
            Assert.Equal("interrupted",recovered.Header().State);
            Assert.True(recovered.Readings<Field>().Count>=count);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            lifetime.Cancel();await running;
            folder.Delete(true);
        }
    }
}
