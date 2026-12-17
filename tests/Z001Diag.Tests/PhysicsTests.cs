using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    private sealed class VirtualClock : TimeProvider
    {
        internal int Seconds;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    [Theory]
    [InlineData("dc",192)]
    [InlineData("ac",110)]
    [InlineData("dc",200)]
    [InlineData("ac",216)]
    public async Task E20Physics(string mode,int groups)
    {
        var clock=new VirtualClock();
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024",groups,clock){Charge=new(data,mode,groups,clock)};
        var reader=new BatteryReader(data,car,clock);
        async Task<BatterySnapshot> At(int second)
        {
            clock.Seconds=second;
            var sample=await reader.Capture(TestContext.Current.CancellationToken,true);
            Assert.Equal(clock.GetUtcNow().UtcDateTime,sample.At);
            Assert.Equal(groups,sample.Cells!.Length);
            Assert.InRange(Math.Abs(sample.Cells.Sum()-sample.Number("pack_voltage")!.Value),0,0.006m);
            Assert.Equal(28,sample.Temperatures!.Length);
            Assert.Equal(91m,sample.Number("soh_bms"));
            return sample;
        }
        var start=await At(0);
        Assert.NotEqual(start.Number("hv_soc"),start.Number("display_soc"));
        var pause=await At(300);
        Assert.Equal(0.3m,pause.Number("pack_current"));
        Assert.Equal(-0.7m,(await At(302)).Number("pack_current"));
        Assert.Equal(1.3m,(await At(306)).Number("pack_current"));
        Assert.StartsWith("paused",pause.Fields["charge_state"].Text);
        Assert.Equal(0m,pause.Number("pilot_duty"));
        var resume=await At(330);
        Assert.Equal(pause.Number("charge_counter"),resume.Number("charge_counter"));
        Assert.Equal("charging",resume.Fields["charge_state"].Text);
        var end=await At(mode=="dc"?660:11496);
        Assert.Equal(45m,end.Number("hv_soc"));
        Assert.Equal(47775m,end.Number("charge_counter")-start.Number("charge_counter"));
        Assert.True(end.Number("charge_energy_counter")>start.Number("charge_energy_counter"));
    }
}
