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
}
