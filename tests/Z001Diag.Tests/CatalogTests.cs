using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Core;

namespace Z001Diag.Tests;

public sealed class CatalogTests
{
    [Fact]
    public void MigrationPreservesStageZero()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "stage0.json.gz"));
        using var zip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        var catalog = new Catalog();
        foreach (var (kind, rows) in JsonNode.Parse(zip)!.AsObject())
            foreach (var row in rows!.AsArray())
            {
                var current = catalog.Get(kind, (string)row!["id"]!);
                if (kind=="signals" && (string?)row["id"] is "hv_soc" or "pack_current" or "pack_voltage" or "vddm_speed" or "low_volt_rail")
                {
                    Assert.False((bool)row["drive_safe"]!);
                    row["drive_safe"]=true; // LIVE-05, approved change since stage zero.
                }
                foreach (var (key, value) in row.AsObject())
                    Assert.True(JsonNode.DeepEquals(value, current[key]), $"{kind}/{row["id"]}/{key}");
            }
    }

    [Fact]
    public void EveryResearchExampleMatches()
    {
        Catalog catalog = new();
        Assert.Equal(76, catalog.Rows("signals").Count());
        Assert.Equal(23, catalog.Hazards.Count);
        foreach (var signal in catalog.Rows("signals"))
        {
            Assert.Equal("experimental", (string?)signal["confidence_by_profile"]!["zeekr001_2024"]);
            foreach (var example in signal["examples"]!.AsArray())
            {
                var reading = Decoder.Decode(signal, Convert.FromHexString((string)example!["raw"]!));
                var expected = example["value"]!;
                if (expected.ToString() == "not available") Assert.Equal(ReadingStatus.Unavailable, reading.Status);
                else if (expected is JsonValue scalar && scalar.TryGetValue<decimal>(out var number))
                    Assert.InRange(Math.Abs(number - Assert.IsType<decimal>(reading.Value)), 0, 0.0000005m);
                else if (expected is JsonArray items)
                    Assert.Equal(items.Select(i => (decimal)i!), Assert.IsType<List<object?>>(reading.Value).Cast<decimal>());
                else Assert.Equal(expected.ToString(), reading.Value);
            }
        }
    }

    [Fact]
    public void LocalDocumentsAreAtomicAndDiagnosed()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(path.FullName, "dids"));
            File.WriteAllText(Path.Combine(path.FullName, "dids", "a.yaml"), "- id: F190\n  did: F190\n  source: project\n  status: experimental\n  name_ru: Test");
            File.WriteAllText(Path.Combine(path.FullName, "dids", "b.yaml"), "bad:");
            List<string> errors = [];
            var catalog = new Catalog(path.FullName, errors.Add);
            Assert.Single(errors);
            Assert.Equal("Test", (string?)catalog.Get("dids", "F190")["name_ru"]);
        }
        finally { path.Delete(true); }
    }

    [Fact]
    public void SpecialFormatsAndStatuses()
    {
        static Reading D(string json, string raw) => Decoder.Decode(JsonNode.Parse(json)!.AsObject(), Convert.FromHexString(raw));
        Assert.Equal(-128m, D("""{"type":"s","endian":"LE"}""", "80FF").Value);
        Assert.Equal(3m, D("""{"type":"bits","bit":2,"width":2}""", "0C").Value);
        Assert.Equal("A", D("""{"type":"ascii-hex"}""", "3431").Value);
        Assert.Equal("A", D("""{"type":"ascii"}""", "41").Value);
        Assert.Equal("1234", D("""{"type":"bcd"}""", "1234").Value);
        Assert.Equal(ReadingStatus.Raw, D("""{"type":"bcd"}""", "F0").Status);
        Assert.Equal(ReadingStatus.LengthMismatch, D("""{"len":3}""", "FF").Status);
        Assert.Equal(ReadingStatus.OutsideRange, D("""{"type":"u","max":2}""", "03").Status);
        Assert.Equal(ReadingStatus.Refused, Decoder.Decode(null, null, 0x31).Status);
        Assert.Equal(ReadingStatus.NoResponse, Decoder.Decode(null, null).Status);
        Assert.Equal(ReadingStatus.Raw, Decoder.Decode(null, [0]).Status);
    }
}
