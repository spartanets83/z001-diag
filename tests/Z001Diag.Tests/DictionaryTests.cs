using Z001Diag.Core;
using System.Text.RegularExpressions;

namespace Z001Diag.Tests;

public class DictionaryTests
{
    [Fact]
    public void ImportedTitlesAndLengths()
    {
        var data = new Catalog();
        var terms = data.Rows("glossary").Select(r => (string)r["en"]!).ToHashSet();
        Assert.Equal(9533,data.Rows("generic").Count());
        var numbers = new Regex("[0-9]+");
        var words = new Regex("[A-Za-z]{2,}");
        foreach (var row in data.Rows("generic"))
        {
            Assert.Equal((string?)row["id"], (string?)row["code"]);
            Assert.True((bool)row["machine_translated"]!);
            string en = (string)row["en"]!, ru = (string)row["ru"]!;
            Assert.Equal(numbers.Matches(en).Select(m=>m.Value), numbers.Matches(ru).Select(m=>m.Value));
            foreach (Match word in words.Matches(ru)) Assert.Contains(word.Value,terms);
        }
        Assert.Equal(5312,data.Rows("p4-lengths").Count());
        Assert.Equal(1,(int)data.Get("p4-lengths","1001-6049")["length"]!);
    }
    [Fact]
    public void TranslationReviewAndOriginal()
    {
        var data=new Catalog();
        var all=data.Rows("generic");
        bool Priority(string id)=>id.StartsWith("U0",StringComparison.Ordinal) ||
            id.StartsWith("P0",StringComparison.Ordinal) && id[2] is >= 'A' and <= 'D';
        foreach (var row in all.Where(r=>Priority((string)r["id"]!))) Assert.True((bool)row["manual_review"]!);
        foreach(var row in all)
        {
            string id=(string)row["id"]!, en=(string)row["en"]!, ru=(string)row["ru"]!;
            if (Regex.IsMatch(id,"^(B|C|U3|P0E|P2[C-E])") ||
                Regex.IsMatch(en,"Hybrid/EV|Charger|Drive Motor|Inverter|Contactor|High Voltage|Interlock|DC/DC",RegexOptions.IgnoreCase))
                Assert.True((bool)row["manual_review"]!,id);
            Assert.False(ru.Count(c=>c==',')>=4 || Regex.IsMatch(ru,"^[A-Z],|Драйвер,|мощность, окно|дифференциал, давление"),id);
            if (en.Contains("A/C Clutch",StringComparison.OrdinalIgnoreCase))
                Assert.Contains("муфт",ru,StringComparison.OrdinalIgnoreCase);
        }
        var book = new DtcBook(data);
        HashSet<string> uncheckedCodes=[];
        foreach(var row in all.Where(r=>r["id"]!.ToString().StartsWith('P')))
        {
            var id=row["id"]!.ToString();
            var hex=DtcBook.Hex(id+"-00");
            var desc=book.Describe(hex,true);
            // Stage 7: a code with a checked meaning in zeekr.yaml is shown with the hand-written text instead.
            if(data.Find("zeekr",id)!=null)
            {
                Assert.Equal("verified",desc.Confidence);
                if(!(bool)row["manual_review"]!)uncheckedCodes.Add(id);
                continue;
            }
            Assert.Equal((bool)row["manual_review"]!,desc.ManualReview);
            Assert.Equal(row["en"]!.ToString(),book.Describe(hex,false).Text);
            if(desc.ManualReview==false)
            {
                uncheckedCodes.Add(id);
                Assert.Null(desc.Text);
                Assert.Equal(row["en"]!.ToString(),desc.Original);
            }
            else Assert.Equal(row["ru"]!.ToString(),desc.Text);
        }
        Assert.Equal(4306,uncheckedCodes.Count);
        foreach(var id in new[]{"P0733","P0783","P25F0","P2BA6","P0881"})Assert.Contains(id,uncheckedCodes);
        var pending = all.First(r => !(bool)r["manual_review"]!);
        var code = DtcBook.Hex((string)pending["id"]! + "-00");
        Assert.Equal((string)pending["en"]!, book.Describe(code,true).Original);
        Assert.Null(book.Describe(code,false).Original);
        Assert.Null(book.Describe("0AA600",true).Original);
        Assert.Contains("упор",data.Get("generic","P05B0")["ru"]!.ToString());
        Assert.Contains("фиксатора",data.Get("generic","P2888")["ru"]!.ToString());
        Assert.Equal("Капот открыт",data.Get("generic","P25A3")["ru"]!.ToString());
        Assert.StartsWith("{\"Original\"",System.Text.Json.JsonSerializer.Serialize(book.Describe(code,true)),StringComparison.Ordinal);
    }
}
