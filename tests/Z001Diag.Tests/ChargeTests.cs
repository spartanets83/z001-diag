using System.Net;
using System.Text.Json;
using Z001Diag.Core;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    private static readonly Nominal Plate=new(150,"Ah","full","user");
    internal static async Task<List<ChargePoint>> ChargeSeries(Catalog data,string mode)
    {
        var clock=new VirtualClock();
        var car=new Vehicle(data,"zeekr001-2024",192,clock){Charge=new(data,mode,192,clock)};
        var reader=new BatteryReader(data,car,clock);
        List<ChargePoint> list=[];
        int duration=mode!="ac"?660:11496;
        var times=Enumerable.Range(0,duration/(mode!="ac"?5:30)+1).Select(i=>i*(mode!="ac"?5:30))
            .Concat([299,300,329,330,duration]).Distinct().Order();
        foreach(int second in times)
        {
            clock.Seconds=second;
            var observation=await reader.Capture(TestContext.Current.CancellationToken,true,only:ChargeAnalysis.Channels);
            list.Add(ChargePoint.From(observation)!);
        }
        return list;
    }

    [Theory]
    [InlineData("ac")]
    [InlineData("dc")]
    public async Task E18Capacity(string mode)
    {
        var data=new Catalog();
        var points=await ChargeSeries(data,mode);
        var report=ChargeAnalysis.Calculate(data,points,Plate);
        Assert.Null(report.Reason);
        Assert.Equal(35m,report.Delta);
        Assert.Equal("BMS",report.SocSource);
        Assert.Equal(91m,report.CounterHealth);
        Assert.InRange(report.IntegratedHealth!.Value,89,93);
        Assert.InRange(report.Resistance!.Value,32,48);
        Assert.True(report.ErrorAh>0 && report.EnergyKwh>0);
        Assert.Equal(30,Assert.Single(report.Pauses).Seconds);
        Assert.Equal("pilotOff",report.Pauses[0].Cause);
        Assert.Equal("chargeDelta",ChargeAnalysis.Calculate(data,points.Take(4).ToList(),Plate).Reason);
        Assert.Equal("chargeTemp",ChargeAnalysis.Calculate(data,points.Select(p=>p with {High=41}).ToList(),Plate).Reason);
        Assert.Equal("chargeGap",ChargeAnalysis.Calculate(data,[points[0],points[^1]],Plate).Reason);
        var pause=points.Select(p=>p.At<DateTime.UnixEpoch.AddSeconds(200)?p:p with {Current=0}).ToArray();
        Assert.Equal("chargePause",ChargeAnalysis.Calculate(data,pause,Plate).Reason);
        var reset=points.ToArray();
        reset[^1]=reset[^1] with {Counter=0};
        Assert.Null(ChargeAnalysis.Calculate(data,reset,Plate).CounterAh);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(120)]
    [InlineData(121)]
    public void MissingSeries(int seconds)
    {
        var data=new Catalog();
        var points=Enumerable.Range(0,601).Select(i=>new ChargePoint(DateTime.UnixEpoch.AddSeconds(i),
            10+i/10m,-54,null,20,25,i*0.015m,null,null,null,0)).ToArray();
        foreach(int start in new[]{0,150,600-seconds})
        {
            var series=points.Select((p,i)=>(i>start || start==0) && (i<start+seconds || start+seconds==600)
                ?p with {Current=null,Soc=null,Counter=null,Low=null,High=null}:p).ToArray();
            var result=ChargeAnalysis.Calculate(data,series,Plate);
            Assert.Null(result.EnergyKwh);
            Assert.Null(result.Resistance);
            if(seconds>120) Assert.Equal("chargeGap",result.Reason);
            else
            {
                Assert.Null(result.Reason);
                Assert.Equal(15m,result.CounterAh);
                Assert.Equal(15m,decimal.Round(result.IntegratedAh!.Value,4));
            }
        }
        var onlyCounter=ChargeAnalysis.Calculate(data,points.Select(p=>p with {Current=null}).ToArray(),Plate);
        Assert.Equal(15m,onlyCounter.CounterAh);
        Assert.Null(onlyCounter.IntegratedAh);
        var onlyCurrent=ChargeAnalysis.Calculate(data,points.Select(p=>p with {Counter=null}).ToArray(),Plate);
        Assert.NotNull(onlyCurrent.IntegratedAh);
        Assert.Null(onlyCurrent.CounterAh);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(120)]
    [InlineData(150)]
    public void NoisyPauses(int duration)
    {
        var data=new Catalog();
        foreach(decimal amps in new[]{15m,273m})
        {
            var points=Enumerable.Range(0,601).Select(i=>{
                bool pause=i>=100 && i<100+duration;
                decimal sensor=(pause && i!=110?0:-amps)+0.3m+(i%2==0?1:-1);
                return new ChargePoint(DateTime.UnixEpoch.AddSeconds(i),10+i/10m,sensor,400,20,25,
                    null,null,pause?0:5,pause?"paused":"charging",0);
            }).ToArray();
            var result=ChargeAnalysis.Calculate(data,points,Plate);
            Assert.Equal(duration,Assert.Single(result.Pauses).Seconds);
            Assert.Equal("pilotOff",result.Pauses[0].Cause);
            Assert.Equal(duration>120?"chargePause":null,result.Reason);
            points[100]=points[100] with {Pilot=5,State="charging"};
            Assert.Equal("charging",points[100+duration].State);
            var edge=Assert.Single(ChargeAnalysis.Calculate(data,points,Plate).Pauses);
            Assert.Equal(duration,edge.Seconds);
            Assert.Equal("pilotOff",edge.Cause);
            var last=99+duration;
            points[last]=points[last] with {Pilot=5,State="charging"};
            var early=Assert.Single(ChargeAnalysis.Calculate(data,points,Plate).Pauses);
            Assert.Equal("pilotOff",early.Cause);
            Assert.Equal(duration,early.Seconds);
            points[last]=points[last] with {State="paused"};
            Assert.Equal("pilotOff",Assert.Single(ChargeAnalysis.Calculate(data,points,Plate).Pauses).Cause);
            points[112]=points[112] with {Pilot=5};
            Assert.Equal("unknown",Assert.Single(ChargeAnalysis.Calculate(data,points,Plate).Pauses).Cause);
            points[120]=points[120] with {Current=null};
            Assert.Equal(2,ChargeAnalysis.Calculate(data,points,Plate).Pauses.Length);
        }
    }

    [Fact]
    public async Task EstimatedNominal()
    {
        const string mode="estimated";
        var data=new Catalog();
        var points=await ChargeSeries(data,mode);
        var unknown=ChargeAnalysis.Calculate(data,points, new(100,"kWh","unknown","profile"));
        Assert.True(unknown.Preliminary);
        Assert.Null(unknown.CounterHealth);
        Assert.Null(unknown.Health);
        Assert.NotNull(unknown.EnergyKwh);
        var snapshot=await new BatteryReader(data,new Vehicle(data,"zeekr001-2024",192)
            {Charge=new(data,mode,192)}).Capture(TestContext.Current.CancellationToken,true);
        var estimated=ChargeAnalysis.Calculate(data,points,unknown.Reference,snapshot,"NCM");
        Assert.True(estimated.Preliminary);
        Assert.NotNull(estimated.Estimate);
        Assert.Equal("project-ncm-assumption",estimated.Estimate.Source);
        Assert.Equal("experimental",data.Get("thresholds","nominal_NCM")["status"]!.ToString());
        Assert.Equal(estimated.Estimate,JsonSerializer.Deserialize<ChargeResult>(JsonSerializer.Serialize(estimated))!.Estimate);
        Assert.InRange(estimated.Upper!.Value-estimated.Lower!.Value,0,8);
        Assert.InRange(91m,estimated.Lower!.Value,estimated.Upper!.Value);
        Assert.Null(ChargeAnalysis.Calculate(data,points,unknown.Reference,snapshot,"unknown").Health);
        Assert.Null(ChargeAnalysis.Calculate(data,points,unknown.Reference! with {Basis="usable"},snapshot,"NCM").Health);
        var old=JsonSerializer.Serialize(unknown);
        Assert.Null(JsonSerializer.Deserialize<ChargeResult>(old.Insert(1,"\"EnergyHealth\":99,"))!.Health);
        var inconsistent=ChargeAnalysis.Calculate(data,points,new(75,"kWh","full","user"),snapshot,"NCM");
        Assert.True(inconsistent.Inconsistent);
        Assert.Null(inconsistent.Health);
        Assert.Null(inconsistent.Upper);
        Assert.NotNull(inconsistent.CounterAh);
        var truth=data.Get("charging",mode);
        decimal mean=3.37m+0.006m*50+0.000015m*10000/3;
        Assert.InRange(mean*192*(decimal)truth["nominal_ah"]!/1000,99,101);
        Assert.NotEqual(estimated.Estimate.MidV,mean);
    }

    [Fact]
    public void IndependentNominal()
    {
        var data=new Catalog();
        var snapshot=new BatterySnapshot(DateTime.UnixEpoch,new(){
            ["cell_group_voltages"]=new("cell_group_voltages","1635","DA31","",DateTime.UnixEpoch,"test","Value","V",
                Array:Enumerable.Repeat(3.81m,110).ToArray())
        });
        var series=Enumerable.Range(0,361).Select(i=>new ChargePoint(DateTime.UnixEpoch.AddSeconds(i*10),
            10+i/9m,-85.44m,110*(3.81m+(i-180)*0.001m)+3.4m,20,25,85.44m*i/360,null,5,"charging",0)).ToArray();
        var estimate=ChargeAnalysis.Calculate(data,series,new(100,"kWh","unknown","profile"),snapshot,"NCM");
        Assert.Equal(213.6m,estimate.CounterAh);
        Assert.InRange(88m,estimate.Lower!.Value,estimate.Upper!.Value);
        Assert.InRange(estimate.Health!.Value,86,87);
        Assert.NotEqual(3.81m,estimate.Estimate!.MidV);
    }

    [Fact]
    public async Task E18Realtime()
    {
        if(Environment.GetEnvironmentVariable("Z001_E18") is not string folder) return;
        await Task.WhenAll(RunCharge(folder,"dc",39166),RunCharge(folder,"estimated",39168));
    }

    private static async Task RunCharge(string folder,string mode,int port)
    {
        string name=mode=="dc"?"E-18":"E-18-estimated";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(13));
        var token=limit.Token;
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024",192);
        var endpoint=new IPEndPoint(IPAddress.Loopback,port);
        var server=new Server(endpoint,car,new(Announce:true,DelayMin:0,DelayMax:0));
        var running=server.RunAsync(token);
        string file=Path.Combine(folder,name+".jsonl");
        if(File.Exists(file)) File.Move(file,Path.Combine(folder,$"E-18-{Guid.NewGuid():N}.jsonl"));
        using var log=new TraceWriter(file,endpoint.Address,endpoint.Address,0xe80,"sea",true);
        try
        {
            await using var link=new Connection(data,"sea",Z001Diag.Protocols.SelectedAdapter.Find(endpoint.Address),
                endpoint.Address,log,log.Reject,new(12,11.8m,60),endpoint.Port);
            await link.Connect(token);
            var reader=new BatteryReader(data,link,TimeProvider.System);
            List<ChargePoint> points=[];
            car.Charge=new(data,mode,192,TimeProvider.System);
            var snapshot=await reader.Capture(token,true);
            do
            {
                await link.Refresh(token);
                var shot=await reader.Capture(token,true,only:ChargeAnalysis.Channels);
                points.Add(ChargePoint.From(shot)??throw new InvalidDataException());
                if(points[^1].Soc>=45) break;
                await Task.Delay(1500,token);
            }while(true);
            var result=mode=="dc"?ChargeAnalysis.Calculate(data,points,Plate):
                ChargeAnalysis.Calculate(data,points,new(100,"kWh","unknown","profile"),snapshot,"NCM");
            File.WriteAllText(Path.Combine(folder,name+"-truth.json"),data.Get("charging",mode).ToJsonString());
            var runtime=(points[^1].At-points[0].At).TotalSeconds;
            File.WriteAllText(Path.Combine(folder,name+".json"),JsonSerializer.Serialize(new{runtime,result,points},new JsonSerializerOptions{WriteIndented=true}));
            Assert.InRange(runtime,600,720);
            Assert.Equal("pilotOff",Assert.Single(result.Pauses).Cause);
            Assert.Null(result.Reason);
            if(mode=="dc")
            {
                Assert.InRange(result.CounterHealth!.Value,89,93);
                Assert.InRange(result.IntegratedHealth!.Value,89,93);
            }
            else
            {
                Assert.True(result.Preliminary);
                Assert.NotNull(result.Estimate);
                Assert.InRange(91m,result.Lower!.Value,result.Upper!.Value);
                Assert.InRange(result.Upper.Value-result.Lower.Value,0,8);
            }
            Assert.Empty(new TraceFile(file).Audit(data.Hazards,data.DriveSafe));
        }
        finally { limit.Cancel();await running; }
    }
}
