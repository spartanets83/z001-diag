using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public sealed class LoadTests
{
    [Fact]
    public void LimitsUseSlidingWindowsAcrossModeChanges()
    {
        var load = new RequestLoad();
        for (int i = 0; i < 30; i++)
            load.Record(i * 10_000, false, [1]);
        Assert.Equal(700_000, load.RequiredDelayUs(300_000, false, []));
        Assert.Equal(980_000, load.RequiredDelayUs(300_000, true, [1]));
        Assert.Throws<GuardViolation>(() => load.Record(300_000, false, []));
        load.Record(1_300_000, true, [1, 2]);
        load.Record(1_310_000, true, [2]);
        Assert.Equal(980_000, load.RequiredDelayUs(1_320_000, true, [2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => load.RequiredDelayUs(0, false, []));
    }

    [Fact]
    public void OnlyLowerLoadSettingsAreAccepted()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RequestLoad(9_999));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RequestLoad(10_000, 31));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RequestLoad(10_000, 30, 11));
        var load = new RequestLoad(100_000, 1, 1);
        load.Record(0, false, []);
        Assert.Equal(1_000_000, load.RequiredDelayUs(0, false, []));
    }
}
