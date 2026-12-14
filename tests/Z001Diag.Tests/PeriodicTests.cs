using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class PeriodicTests
{
    [Fact]
    public async Task PeriodicLateRepliesEveryThird()
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token=lifetime.Token;
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024");
        var endpoint=new IPEndPoint(IPAddress.Loopback,TestPorts.Get(39160));
        var config=new Scenario(Announce:true,DelayMin:0,DelayMax:0);
        var server=new Server(endpoint,car,config);
        var running=server.RunAsync(token);
        try
        {
            string path=Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl");
            using var log=new TraceWriter(path,endpoint.Address,endpoint.Address,0xe80,"sea",true);
            await using var connection=new Connection(data,"sea",SelectedAdapter.Find(endpoint.Address),
                endpoint.Address,log,log.Reject,new(12,11.8m,60),endpoint.Port);
            await connection.Connect(token);
            server.Configure(config with { LateEvery=3 });
            int missing=0;
            ushort[] dids=[0xf190,0xf197,0xf189,0xf18c,0xf191,0xf180,0xf186];
            for (int i=0;i<15;i++)
            {
                var request=ReadRequest.Identifiers(dids[i%dids.Length]);
                var reply=await connection.ReadAsync(connection.Gateway,request,token);
                if (reply.Count==0) { missing++;continue; }
                var expected=Assert.Single(car.Respond(connection.Gateway,request.Uds.ToArray()));
                Assert.Equal(expected.Bytes,Assert.Single(reply).Bytes);
            }
            Assert.Equal(5,missing);
            Assert.Equal(1,server.Activations);
            var file=new TraceFile(path);
            Assert.Contains(file.Records,r=>(string?)r["note"]=="late response");
            Assert.Empty(file.Audit(data.Hazards));
        }
        finally {lifetime.Cancel();await running;}
    }
}
