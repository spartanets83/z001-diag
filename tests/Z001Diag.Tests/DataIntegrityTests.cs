using System.Text.RegularExpressions;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public sealed class DataIntegrityTests
{
    [Fact]
    public void EmbeddedDataHasNoPersonalIdentifiersAndResolvesSources()
    {
        var catalog = new Catalog();
        var sources = catalog.Rows("sources").Select(row => (string)row["id"]!).ToHashSet();
        foreach (string table in new[] { "modules", "dids", "signals", "vehicles", "ftb", "status-bits", "hazards", "packs", "thresholds", "models" })
            foreach (var row in catalog.Rows(table))
            {
                Assert.Contains((string)row["source"]!, sources);
                string json = row.ToJsonString();
                foreach (Match match in Regex.Matches(json, @"(?<![A-Z0-9])[A-HJ-NPR-Z0-9]{17}(?![A-Z0-9])"))
                    Assert.StartsWith("XXX", match.Value, StringComparison.Ordinal);
                Assert.DoesNotMatch(@"(?<![A-Za-z0-9])\d{15}(?![A-Za-z0-9])", json);
            }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ModelRecoversAfterSixtySecondsAndSessionExpires()
    {
        var time = new Clock();
        var model = new Vehicle(new Catalog(), "zeekr001-2024", clock: time);
        Assert.Empty(model.Respond(0x1301, [0x22, 0xee, 0x13]));
        time.Now = time.Now.AddSeconds(59);
        Assert.Empty(model.Respond(0x1301, [0x3e, 0]));
        time.Now = time.Now.AddSeconds(1);
        Assert.Single(model.Respond(0x1301, [0x3e, 0]));
        Assert.Single(model.Respond(model.Gateway, [0x10, 3]));
        Assert.Equal(3, Assert.Single(model.Respond(model.Gateway, [0x22, 0xf1, 0x86])).Bytes[^1]);
        time.Now = time.Now.AddSeconds(6);
        Assert.Equal(1, Assert.Single(model.Respond(model.Gateway, [0x22, 0xf1, 0x86])).Bytes[^1]);
    }
}
