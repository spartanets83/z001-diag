using System.Text.Json;
using Z001Diag.Adb;
namespace Z001Diag.Tests;

public sealed class VehicleTests
{
    [Fact]
    public async Task AospValues()
    {
        using var fake=new FakeDevice();
        var token=TestContext.Current.CancellationToken;
        var client=new AdbClient(fake.Exe);
        await client.DiscoverAsync(token);
        Assert.True(client.Select("TEST2"));
        const string good="CarPropertyValue{mPropertyId=0x11600309, mAreaId=0, mStatus=0, mTimestampNanos=123456789012345, mValue=56234.0}";
        async Task<Measurement> Read(string response,string dump=good)
        {
            File.WriteAllText(fake.PathTo("responses.json"),JsonSerializer.Serialize(new Dictionary<string,string>{
                ["shell dumpsys car_service"]=dump,
                ["shell cmd car_service get-property-value 291504905 0"]=response
            }));
            var values=await client.VehicleAsync([new("EV_BATTERY_LEVEL","291504905",0,"Wh"),
                new("INFO_EV_BATTERY_CAPACITY","291504390",0,"Wh")],token);
            if(values[0].Value is null or <0 || values[0].Cached)Assert.Equal(2,values.Count);
            else Assert.Equal(values[0].Value/1000,values[2].Value);
            return values[0];
        }
        Assert.Equal(56234,(await Read(good)).Value);
        Assert.Equal(44,(await Read("value=44")).Value);
        Assert.Equal(-3,(await Read("mValue=[-3]")).Value);
        var array=await Read(good.Replace("56234.0","[2, 3]"));
        Assert.Equal(new decimal[]{2,3},array.Elements);
        Assert.Null(array.Value);
        foreach(string bad in new[]{good.Replace("309","310"),good.Replace("AreaId=0","AreaId=1"),
            good.Replace("Status=0","Status=2"),good.Replace("mValue","mValue=12, mValue")})
        {
            var failure=await Read(bad);
            Assert.Null(failure.Value);
            Assert.Contains("***",failure.Diagnostics![0].Text);
        }
        Assert.True((await Read("unknown",good.Replace("AreaId=0","AreaId=1")+good)).Cached);
        Assert.Null((await Read("unknown",good+good)).Value);
        var unknown=await Read("new "+PrivacyTests.Input+new string('я',3000),"unknown");
        Assert.Null(unknown.Value);
        var fragment=unknown.Diagnostics![0];
        Assert.True(fragment.Cut);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(fragment.Text),2047,2048);
        PrivacyTests.Clean(fragment.Text);
        fake.Scenario("split");
        File.WriteAllText(fake.PathTo("secret"),PrivacyTests.Input);
        var split=await Read("");
        Assert.Contains(split.Diagnostics!,d=>d.Source.Contains("stderr") && d.Text.Contains("***"));
        PrivacyTests.Clean(JsonSerializer.Serialize(split));
    }
}
