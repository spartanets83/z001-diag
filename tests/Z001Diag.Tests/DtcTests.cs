using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public class DtcTests
{
    [Fact]
    public void GoldenRecords()
    {
        var bytes=File.ReadAllLines(Path.Combine(AppContext.BaseDirectory,"Traces","dtc.txt"))
            .Select(s=>Convert.FromHexString(s)).ToArray();
        foreach (int i in new[]{0,1,2,3,6})
        {
            var entries=DtcResponse.Entries(bytes[i],bytes[i][1]);
            Assert.Equal("0AA61C",entries[0].Code);
            Assert.Equal(bytes[i][i==0?6:bytes[i].Length-1],entries[0].Value);
            Assert.Throws<InvalidDataException>(()=>DtcResponse.Entries(bytes[i][..^1],bytes[i][1]));
        }
        var decoder=new DtcDecoder(new(),true);
        var snap=ReadRequest.DtcRecord(0x0aa61c,1,false);
        var rows=decoder.Details("0x1635",snap,bytes[4]);
        Assert.Equal("16980",rows[0].Value);
        Assert.Equal(12.75m,decimal.Parse(rows[1].Value!));
        Assert.Equal("60",rows[2].Value);
        Assert.Equal("unknownDid",rows[3].Problem);
        Assert.Equal("FFFFAA",rows[3].Raw);
        var ext=ReadRequest.DtcRecord(0x0aa61c,255,true);
        var records=decoder.Details("0x1635",ext,bytes[5]);
        Assert.Equal("7",records[0].Value);
        Assert.Equal("028899",records[1].Raw);
        Assert.Throws<InvalidDataException>(()=>decoder.Details("0x1635",snap,bytes[5]));
        Assert.Equal("0107028899",Assert.Single(new DtcDecoder(new(),false).Details("0x1635",ext,bytes[5])).Raw);
        List<DtcPart> Parse(string s)=>decoder.Details("0x1001",snap,Convert.FromHexString("59040AA61C0901"+s));
        Assert.True(Parse("02DD02336049FF")[1].Provisional);
        foreach (var broken in new[]{"02DD02336049","03DD02336049FF","02DD02336049FF00","03DD02336049FFFFFF00"})
        {
            var list=Parse(broken);
            Assert.Equal("hintMismatch",list[1].Problem);
            Assert.StartsWith("6049",list[1].Raw);
            Assert.Equal("33",list[0].Raw);
        }
        Assert.Equal("badCount",Parse("00")[0].Problem);
        Assert.Equal("shortRecord",Parse("01DD0102")[0].Problem);
    }

    [Fact]
    public void AvailabilityGovernsAllCategories()
    {
        var decoder=new DtcDecoder(new(),true);
        for (int mask=0;mask<=255;mask++)
        for (int status=0;status<=255;status++)
        {
            var actual=decoder.Categories((byte)status,(byte)mask,status==0);
            int seen=status&mask;
            Assert.Equal((seen&1)!=0,actual.Contains("active"));
            Assert.Equal((seen&8)!=0,actual.Contains("confirmed"));
            Assert.Equal((seen&12)==4 && (mask&8)!=0,actual.Contains("pending"));
            Assert.Equal((seen&33)==32 && (mask&1)!=0,actual.Contains("history"));
            Assert.Equal((seen&128)!=0,actual.Contains("lamp"));
            Assert.Equal((seen&80)!=0,actual.Contains("incomplete"));
            Assert.Equal(status==0,actual.Contains("permanent"));
        }
    }
}
