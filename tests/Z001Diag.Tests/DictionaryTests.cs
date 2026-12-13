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
    public void E11TranslationSample()
    {
        var data=new Catalog();
        var random=new Random(623657);
        var all=data.Rows("generic").OrderBy(r=>(string)r["id"]!,StringComparer.Ordinal)
            .OrderBy(_=>random.Next()).ToList();
        bool Priority(string id)=>id.StartsWith("U0",StringComparison.Ordinal) ||
            id.StartsWith("P0",StringComparison.Ordinal) && id[2] is >= 'A' and <= 'D';
        foreach (var row in all.Where(r=>Priority((string)r["id"]!))) Assert.True((bool)row["manual_review"]!);
        var lines=new List<string>{"# OBDex · 9ba1ffa · выборка 623657","",
            "Все строки имеют machine_translated: true. Поле manual_review отмечает дополнительную проверку Codex."};
        var seen=new HashSet<string>();
        void Sample(string title,bool priority,int count)
        {
            lines.AddRange(["","## "+title,"","| Код | English | Русский | Проверка |","|---|---|---|---|"]);
            int before=seen.Count;
            foreach (var r in all)
            {
                string id=(string)r["id"]!;
                if (priority && !Priority(id) || !seen.Add(id)) continue;
                string Cell(string field)=>((string)r[field]!).Replace("|","&#124;").Replace("\n"," ");
                lines.Add($"| {id} | {Cell("en")} | {Cell("ru")} | manual_review: {r["manual_review"]!.ToJsonString()} |");
                if (seen.Count-before==count) break;
            }
            Assert.Equal(count,seen.Count-before);
        }
        Sample("100 из всей базы",false,100);
        Sample("30 из P0A00–P0DFF и U0xxx",true,30);
        if (Environment.GetEnvironmentVariable("Z001_TRANSLATION_SAMPLE") is string file)
            File.WriteAllLines(file,lines);
    }
}
