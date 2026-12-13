using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public class ScenarioTests
{
    [Theory]
    [InlineData("zeekr001-2021")]
    [InlineData("zeekr001-2024")]
    [InlineData("polestar4-reference")]
    public void ModelFaults(string id)
    {
        var vehicle=new Vehicle(new Catalog(),id);
        string Reply(ushort address,string bytes)=>Convert.ToHexString(Assert.Single(vehicle.Respond(address,Convert.FromHexString(bytes))).Bytes);
        Assert.Equal(966,Reply(vehicle.Gateway,"1902FF").Length);
        Assert.Equal("7F1912",Reply(vehicle.Gateway,"190A"));
        Assert.Contains("C10087",Reply(0x1301,"1902FF"));
        Assert.Equal("5915FF0AA61C09",Reply(0x1635,"1915"));
        Assert.Equal("59030AA61C010AA61C02",Reply(0x1635,"1903"));
        Assert.EndsWith("FFFFABCD",Reply(0x1635,"19040AA61C02"));
        Assert.EndsWith("010702ABCD",Reply(0x1635,"19060AA61CFF"));
        Assert.Contains("0AA61C33",Reply(0x1635,"1914"));
        Assert.Contains("0A7F1C00",Reply(0x1635,"190A"));
        vehicle.Changed=true;
        Assert.Contains("0A001C05",Reply(0x1635,"1902FF"));
        vehicle.Stress=true;
        Assert.Equal(166,Reply(0x1650,"1902FF").Length);
    }
}
