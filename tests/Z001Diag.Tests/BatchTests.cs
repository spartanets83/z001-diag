using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public class BatchTests
{
    private sealed class Fixture(Vehicle car,string? fault=null):IDiagChannel
    {
        public List<(ushort Target,string Request)> Groups=[];
        public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target,ReadRequest request,CancellationToken token)
        {
            if(request.Uds is [0x22,_,_,_,..])
            {
                Assert.InRange(request.Uds.Length,5,17);
                Groups.Add((target,Convert.ToHexString(request.Uds)));
                if(fault!=null)
                    return Task.FromResult<IReadOnlyList<DiagReply>>(fault==""?[]:[new(target,Convert.FromHexString(fault))]);
            }
            return car.ReadAsync(target,request,token);
        }
    }

    [Theory]
    [InlineData(MultiRead.Iso)]
    [InlineData(MultiRead.Strict)]
    [InlineData(MultiRead.Reject)]
    [InlineData(MultiRead.FirstOnly)]
    public async Task SameAsSingles(MultiRead mode)
    {
        var data=new Catalog();
        var byModule=data.Get("models","zeekr001-2024")["by_module"]!;
        byModule["VGM"]!["F181"]="F18601";
        byModule["BECM"]!["F12C"]="F190";
        byModule["VDDM"]!["F80A"]="AA";
        var car=new Vehicle(data,"zeekr001-2024"){DefaultRead=mode};
        var fixture=new Fixture(car);
        var scan=new Inspection(data,fixture,car.Vin,car.Gateway){IncludeFaults=false};
        var baseline=new Inspection(data,car,car.Vin,car.Gateway){IncludeFaults=false,ProbeGroups=false};
        await baseline.Run(true,TestContext.Current.CancellationToken);
        var passport=await scan.Run(true,TestContext.Current.CancellationToken);
        static Field[] Compare(Inspection s)=>s.Fields.OrderBy(f=>f.Address).ThenBy(f=>f.Did)
            .Select(f=>f with {At=default,Probe=null}).ToArray();
        Assert.Equal(Compare(baseline),Compare(scan));
        Assert.Equal(passport.Blocks,fixture.Groups.Select(g=>g.Target).Distinct().Count());
        foreach(var g in fixture.Groups.GroupBy(g=>g.Target))
        {
            Assert.EndsWith("F186",g.First().Request);
            if(mode==MultiRead.Strict)Assert.Single(g);
            if(mode==MultiRead.Reject)Assert.Equal(3,g.Count());
        }
        if(mode==MultiRead.Iso)
        {
            Assert.Contains(scan.Fields,f=>f.Probe?.Response=="62F18601");
            Assert.Contains(scan.Fields,f=>f.Probe?.Response=="7F2231");
        }
        else Assert.DoesNotContain(scan.Fields,f=>f.Probe!=null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("62000001")]
    [InlineData("62F18601FF")]
    [InlineData("7F2214")]
    [InlineData("7F2222")]
    public async Task InconclusiveProbesFallBack(string fault)
    {
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024");
        var fixture=new Fixture(car,fault);
        var scan=new Inspection(data,fixture,car.Vin,car.Gateway){IncludeFaults=false};
        var passport=await scan.Run(true,TestContext.Current.CancellationToken);
        Assert.Equal(3*passport.Blocks,fixture.Groups.Count);
        Assert.DoesNotContain(scan.Fields,f=>f.Probe!=null || f.Missing);
        Assert.Contains(scan.Fields,f=>f.Did=="F120" && f.Raw=="0102");
    }
}
