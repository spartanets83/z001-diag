using System.Text;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class ModelTests
{
    [Theory]
    [InlineData("zeekr001-2024", 192)]
    [InlineData("zeekr001-2021", 110)]
    [InlineData("polestar4-reference", 110)]
    public void Variants(string profile, int groups)
    {
        var car = new Vehicle(new Catalog(), profile);
        Assert.Equal(groups, car.Groups);
        if (groups == 192) Assert.InRange(car.ModuleCount, 53, 57);
        Assert.Contains(car.Respond(ReadOnlyGuard.Functional, [0x3e, 0]), r => r.Source >= 0x1e00);
        Assert.NotEqual(car.Vin, Encoding.ASCII.GetString(car.Respond(0x1a01, [0x22, 0xf1, 0x90]).Single().Bytes[3..]));
        car.LowVoltage = true;
        Assert.Equal(46, car.Respond(car.Gateway, [0x22, 0xdd, 2]).Single().Bytes[3]);
    }

    [Fact]
    public void GoldenTraces()
    {
        string FileName(string name) => Path.Combine(AppContext.BaseDirectory, "Traces", name);
        var expected = JsonNode.Parse(File.ReadAllText(FileName("expected.json")))!;
        var catalog = new Catalog();
        foreach (string key in new[] { "vin", "soc" })
        {
            string path = FileName(key + ".jsonl");
            Assert.Empty(new TraceFile(path).Audit(catalog.Hazards));
            var replay = new RecordedReplies(path);
            ushort address = key == "vin" ? (ushort)0x1001 : (ushort)0x1635;
            byte[] request = key == "vin" ? [0x22, 0xf1, 0x90] : [0x22, 0x48, 1];
            Assert.Empty(replay.Next(address, [0x3e, 0]));
            var bytes = replay.Next(address, request).Last().Bytes[3..];
            if (key == "vin") Assert.Equal((string?)expected[key], Encoding.ASCII.GetString(bytes));
            else Assert.Equal((decimal)expected[key]!, Core.Decoder.Decode(catalog.Get("signals", "hv_soc"), bytes).Value);
            Assert.Empty(replay.Next(address, request));
        }
    }
}
