using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class LateProbeTests
{
    private sealed class Route(Vehicle car,Connection link,ushort address):IDiagChannel
    {
        public bool CanProbe(ushort target)=>link.CanProbe(target);
        public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target,ReadRequest request,CancellationToken token)=>
            target==address && request.Uds[0]==0x22 ? link.ReadAsync(target,request,token):car.ReadAsync(target,request,token);
    }

    [Fact]
    public async Task Late3SuppressesOnlyAffectedAddress()
    {
        var data=new Catalog();
        data.Get("models","zeekr001-2024")["by_module"]!["BECM"]!["F181"]="F18601";
        var car=new Vehicle(data,"zeekr001-2024");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var ip=IPAddress.Loopback;
        var fast=new Scenario(Announce:true,DelayMin:0,DelayMax:0);
        var server=new Server(new(ip,39196),car,fast);
        int count=0;
        server.Received=(_,_)=>Interlocked.Increment(ref count);
        var running=server.RunAsync(stop.Token);
        var path=Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl");
        try
        {
            using var trace=new TraceWriter(path,ip,ip,0xe80,"sea");
            await using var link=new Connection(data,"sea",SelectedAdapter.Find(ip),ip,trace,trace.Reject,
                new(12,11.8m,60),server.Port);
            await link.Connect(stop.Token);
            const ushort address=0x1635;
            Assert.True(link.CanProbe(address));
            var anchor=ReadRequest.Identifiers(0xf186);
            while(count%3!=0)await link.ReadAsync(address,anchor,stop.Token);
            server.Configure(fast with {LateEvery=3});
            for(int i=1;i<=6;i++)
            {
                var replies=await link.ReadAsync(address,anchor,stop.Token);
                Assert.Equal(i%3==0?0:1,replies.Count);
            }
            Assert.False(link.CanProbe(address));
            server.Configure(fast);
            var actual=new Inspection(data,new Route(car,link,address),car.Vin,car.Gateway){IncludeFaults=false};
            var single=new Inspection(data,car,car.Vin,car.Gateway){IncludeFaults=false,ProbeGroups=false};
            await actual.Run(true,stop.Token);
            await single.Run(true,stop.Token);
            static Field[] Fields(Inspection scan)=>scan.Fields.Where(f=>f.Address=="0x1635")
                .OrderBy(f=>f.Did).Select(f=>f with {At=default}).ToArray();
            Assert.Equal(Fields(single),Fields(actual));
            Assert.Contains(actual.Fields,f=>f.Address=="0x1635" && f.Did=="F181" && f.Raw=="F18601");
            Assert.Contains(actual.Fields,f=>f.Address!="0x1635" && f.Probe!=null);
            Assert.False(link.CanProbe(address));
            // Same ordered subset and same delay phase for both scans. Keep the
            // first supported non-priority DID behind the potential anchor.
            data.Get("identity","sea")["common"]=System.Text.Json.Nodes.JsonNode.Parse(
                """["F180","F186","F189","F18C","F190","F191","F197","F181","F182","F183","F184","F185"]""");
            async Task<Field[]> Delayed(bool probes)
            {
                server.Configure(fast);
                await Task.Delay(1600,stop.Token);
                while(count%3!=0)await link.ReadAsync(address,anchor,stop.Token);
                server.Configure(fast with {LateEvery=3});
                var scan=new Inspection(data,new Route(car,link,address),car.Vin,car.Gateway)
                    {IncludeFaults=false,ProbeGroups=probes};
                await scan.Run(true,stop.Token);
                return Fields(scan);
            }
            var delayed=await Delayed(true);
            Assert.Contains(delayed,f=>f.Missing);
            Assert.Equal(await Delayed(false),delayed);
            var saved=new TraceFile(path);
            Assert.Contains(saved.Records,r=>(string?)r["note"]=="late response");
            Assert.DoesNotContain(saved.Records,r=>(string?)r["dir"]=="tx" && (string?)r["ta"]=="0x1635" &&
                ((string?)r["uds"])?.Length>6);
        }
        finally {stop.Cancel();await running;}
    }
}
