using System.Net;
using System.Text.Json;
using Z001Diag.Adb;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class PrivacyTests
{
    internal static readonly string[] Secrets=["+7 900 111-22-33","8 (900) 111 22 33","+86 138 0000 0000",
        "55.75123,37.61845","55.751230,37.618450","02:00:00:11:22:33","02-00-00-11-22-33",
        "Test Guest WiFi","123456789012345","XXX001AW0RS000827","Guest Phone","owner@example.invalid","FAKEUSER","TEST2","59.934280","30.335099","-14.75","+38.25"];
    internal static string Input=>string.Join("\n",Secrets.Take(4))+"\nLocation[fused "+Secrets[4]+" t=0]\n"+
        Secrets[5]+"\nBSSID="+Secrets[6]+"\nSSID=\""+Secrets[7]+"\"\n"+Secrets[8]+"\n"+Secrets[9]+
        "\nname="+Secrets[10]+"\n"+Secrets[11]+"\naccount="+Secrets[12]+"\n"+Secrets[13]+
        "\nlat=59.934280 lon=30.335099\nlatitude: 59.934280, longitude: 30.335099\nALT = -14.75\nlNg: +38.25";
    internal static void Clean(string text)
    {
        foreach(string value in Secrets)Assert.DoesNotContain(value,text,StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("lat=59.934280")]
    [InlineData("latitude: 59.934280")]
    [InlineData("lon=30.335099")]
    [InlineData("longitude : 30.335099")]
    [InlineData("Lng=-.75")]
    [InlineData("ALT = +230")]
    [InlineData("alt:-12.5e+2")]
    public void NamedLocation(string field)
    {
        Assert.Equal("*** speed=12",Privacy.Mask(field+" speed=12"));
    }

    [Fact]
    public async Task E21Privacy()
    {
        using var fake=new FakeDevice();
        var token=TestContext.Current.CancellationToken;
        var client=new AdbClient(fake.Exe);
        var file=fake.PathTo("audit.jsonl");
        using var trace=new TraceWriter(file,IPAddress.Loopback,IPAddress.Loopback,0xe80,"sea");
        client.Audited+=a=>trace.Multimedia(a.Template,a.Exit,a.Size,a.Hash);
        await client.DiscoverAsync(token);
        Assert.True(client.Select("TEST2"));
        fake.Scenario("split");
        File.WriteAllText(fake.PathTo("secret"),"latitude: 59.934280\n"+Input);
        var result=await client.ReadAsync(new(Query.Uptime),token);
        Assert.Equal(Outcome.Ok,result.Status);
        Assert.Contains("***",result.Text);
        Assert.Contains("***",result.Error);
        Clean(result.Text+result.Error);
        fake.Scenario("normal");
        File.WriteAllText(fake.PathTo("responses.json"),JsonSerializer.Serialize(new Dictionary<string,string>{
            ["shell getprop ro.product.model"]="DHU\n"+Input,
            ["shell logcat -d -b main -t 1000 -v threadtime"]=DateTime.Now.ToString("MM-dd HH:mm:ss.fff")+" 12 34 E Test: "+Secrets[11]
        }));
        var report=await client.InspectAsync(TimeSpan.FromDays(1),"Test",token);
        Assert.Contains(report.Fields,f=>f.Value=="ZEEKR OS 6.0");
        Assert.Contains(report.Fields,f=>f.Value=="45.5 °C");
        Assert.Contains(report.Fields,f=>f.Value=="versionName=6.0");
        Assert.Contains(report.Events,e=>e.Key=="errors" && e.Value!.Contains("***",StringComparison.Ordinal));
        Clean(JsonSerializer.Serialize(report));
        Clean(File.ReadAllText(file));
        var audit=new TraceFile(file);
        Assert.Empty(audit.Audit([]));
        Assert.Equal(fake.Journal.Length,audit.Records.Count);
        audit.Records[0]["template"]="shell reboot";
        Assert.NotEmpty(audit.Audit([]));
        if(Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string folder)File.Copy(file,Path.Combine(folder,"adb.jsonl"));
    }
}
