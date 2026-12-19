using Z001Diag.Core;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public sealed partial class BatteryTests
{
    [Fact]
    public async Task VoltageFormats()
    {
        var data=new Catalog();
        var model=data.Get("models","zeekr001-2024")["signals"]!;
        var reader=new BatteryReader(data,new Vehicle(data,"zeekr001-2024",192));
        var row=data.Get("signals","pack_voltage");
        var example=row["variants"]![0]!["example"]!;
        var raw=example["raw"]!.ToString();
        model["497C"]=raw;
        model["DA31"]=string.Concat(Enumerable.Repeat("0EBA",192));
        foreach(bool demo in new[]{true,false})
        {
            model["497C"]=raw;
            var shot=await reader.Capture(TestContext.Current.CancellationToken,demo);
            Assert.Equal((decimal)example["value"]!,shot.Number("pack_voltage"));
            Assert.Equal(shot.Number("pack_voltage"),Decoder.Decode(row,Convert.FromHexString(raw)).Value);
            model["497C"]="00010000";
            var missing=ChargePoint.From(await reader.Capture(TestContext.Current.CancellationToken,demo));
            Assert.Null(missing.Volts);
            Assert.NotNull(missing.Current);
            Assert.Contains("LengthMismatch",missing.Missing);
        }
        Assert.Equal(ReadingStatus.OutsideRange,Decoder.Decode(row,[255,255,255]).Status);
    }

    [Fact]
    public async Task E17LengthAndMissingFormula()
    {
        var token=TestContext.Current.CancellationToken;
        var data=new Catalog();
        var model=data.Get("models","zeekr001-2024")["signals"]!;
        model["497C"]="A40E";
        var reader=new BatteryReader(data,new Vehicle(data,"zeekr001-2024",194));
        var definitions=reader.Definitions().ToList();
        Assert.Equal(definitions.Count,definitions.DistinctBy(r=>r["id"]!.ToString()).Count());
        foreach (var r in definitions.Where(r=>r["raw"]!=null))
        {
            Assert.NotNull(data.Find("sources",r["source"]!.ToString()));
            var actual=Decoder.Decode(r,Convert.FromHexString(r["raw"]!.ToString()));
            Assert.InRange(Math.Abs((decimal)r["expected"]!-(decimal)actual.Value!),0,0.0001m);
        }
        foreach(var input in new[]{"groups","010203","00",string.Concat(Enumerable.Repeat("0F46",192))+"FFFFFFFF"})
        {
            model["DA31"]=input;
            var shot=await reader.Capture(token);
            Assert.Null(shot.Range);
            var rating=Assessment.Evaluate(data,shot,"NCM");
            Assert.Equal(Grade.Unknown,rating.Overall);
            Assert.Equal(12.75m,rating.Ratings.Single(r=>r.Key=="supply").Value);
            Assert.Equal("ambiguousLength",shot.Fields["cell_group_voltages"].Status);
            Assert.Equal(input=="groups"?776:input.Length,shot.Fields["cell_group_voltages"].Raw.Length);
            Assert.False(shot.Fields.ContainsKey("hvil")); // stage 7: demo-only formulas are not listed for a vehicle
            Assert.NotNull(shot.Temperatures);
            Assert.NotNull(shot.Power);
            Assert.Equal(61.262m,shot.Number("hv_soc"));
        }
        model["DA31"]=string.Concat(Enumerable.Repeat("460F",110));
        Assert.Equal("ambiguousScale",(await reader.Capture(token)).Fields["cell_group_voltages"].Status);
        model["DA31"]=string.Concat(Enumerable.Repeat("0F46",110));
        model["497C"]="2710";
        Assert.Equal("sumMismatch",(await reader.Capture(token)).Fields["cell_group_voltages"].Status);
    }
}
