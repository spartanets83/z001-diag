using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public class InspectionTests
{
    [Theory]
    [InlineData("zeekr001-2021",400)]
    [InlineData("zeekr001-2024",800)]
    [InlineData("polestar4-reference",400)]
    public async Task E06AndE07(string profile, int voltage)
    {
        var data = new Catalog();
        var car = new Vehicle(data,profile);
        Inspection Scan() => new(data,car,car.Vin,car.Gateway);
        var token = TestContext.Current.CancellationToken;
        var a = Scan();
        var first = await a.Run(true,token);
        Assert.Equal(profile,first.Profile);
        Assert.Equal(voltage,first.Voltage);
        Assert.Equal(car.Groups,first.Groups);
        // З7-3: the passport counts faults only (bits 0, 2, 3, 7 or permanent); all 124 codes stay in the check.
        Assert.Equal(124,a.Check!.Codes.Count);
        Assert.Equal(a.Check.Faults,first.Errors);
        Assert.InRange(first.Errors,1,123);
        Assert.Equal("16980",first.Odometer);
        Assert.Contains(a.Modules,m=>m.Name=="HUD" && m.Physical && !m.Functional);
        Assert.Contains(a.Modules,m=>m.Name=="WAM" && !m.Responded);
        Assert.Contains(a.Modules,m=>m.Name=="CEM" && m.Foreign);
        Assert.Contains(a.Modules,m=>m.Status=="unknown");
        Assert.Contains(a.Fields,f=>f.Value=="AWD 02");
        Assert.Contains(a.Fields,f=>f.Nrc==0x31);
        Assert.Equal(65,a.Fields.Count(f=>f.Address=="0x1001"));
        car.Software = "02.00";
        var b = Scan();
        var second = await b.Run(true,token);
        var changes = Inspection.Compare(data,first,second,a.Modules,b.Modules,a.Fields,b.Fields).ToList();
        Assert.Equal(first.Blocks,changes.Count);
        Assert.All(changes,c=>Assert.Equal("updated",c.Kind));
        var unknown = new Inspection(data,car,"XXXABC000RS000001",car.Gateway);
        Assert.Equal("sea",(await unknown.Run(false,token)).Profile);
    }
}
