using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    [Theory]
    [InlineData(110)]
    [InlineData(192)]
    [InlineData(200)]
    [InlineData(216)]
    public async Task E17RobustGroups(int groups)
    {
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024",groups){Charge=new(data,"rest",groups)};
        var shot=await new BatteryReader(data,car).Capture(TestContext.Current.CancellationToken,true);
        var result=Assessment.Evaluate(data,shot,"NCM");
        Assert.Equal(37,shot.Range!.Lowest);
        Assert.Equal([37],result.Outliers);
        Assert.Equal([7],result.Hot);
        Assert.Equal(Grade.Poor,result.Overall);
        Assert.Equal(Grade.Attention,result.Ratings.Single(x=>x.Key=="cellSpread").Level);
        Assert.Equal(Grade.Normal,result.Ratings.Single(x=>x.Key=="supply").Level);
        Assert.Equal(Grade.Poor,Assessment.Evaluate(data,shot,"LFP").Ratings.Single(x=>x.Key=="cellSpread").Level);
        shot.Cells![10]-=0.020m;
        Assert.Equal([11,37],Assessment.Evaluate(data,shot,"NCM").Outliers);
        shot.Fields["pack_current"]=shot.Fields["pack_current"] with {Number=5};
        Assert.Equal(Grade.Unknown,Assessment.Evaluate(data,shot,"NCM").Ratings.Single(x=>x.Key=="cellSpread").Level);
        shot.Fields.Remove("cell_group_voltages");
        var missing=Assessment.Evaluate(data,shot,null);
        Assert.Empty(missing.Outliers);
        Assert.Equal(Grade.Unknown,missing.Ratings.Single(x=>x.Key=="weakGroups").Level);
    }
}
