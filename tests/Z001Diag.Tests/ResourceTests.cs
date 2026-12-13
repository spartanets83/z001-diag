using System.Text.Json;
using System.Text.RegularExpressions;
using Z001Diag.App;

namespace Z001Diag.Tests;

public sealed class ResourceTests
{
    [Fact]
    public void UiResourcesHaveTheSameKeysAndNoInlineCaptions()
    {
        Dictionary<string,string> Read(string locale)
        {
            using var file=typeof(Desktop).Assembly.GetManifestResourceStream($"Z001Diag.App.Strings.{locale}.json");
            return JsonSerializer.Deserialize<Dictionary<string,string>>(file!)!;
        }
        var en=Read("en");
        var ru=Read("ru");
        Assert.Equal(ru.Keys.Order(),en.Keys.Order());
        foreach (var (key,value) in en)
        {
            Assert.NotEmpty(ru[key]);
            Assert.Equal(value.Split(';').Length,ru[key].Split(';').Length);
        }
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Z001Diag.slnx"))) root=root.Parent!;
        foreach(string file in Directory.GetFiles(Path.Combine(root.FullName,"src","Z001Diag.App"),"*.cs"))
        {
            string code=File.ReadAllText(file);
            Assert.DoesNotMatch("[а-яА-ЯёЁ]",code);
            Assert.DoesNotMatch("""(?:Label\(|Content\s*=|PlaceholderText\s*=|ActionButton\()\s*"[A-Za-z]+ [A-Za-z]+""",code);
            foreach (Match match in Regex.Matches(code,"""\bT\("([a-zA-Z]+)"\)"""))
                Assert.True(en.ContainsKey(match.Groups[1].Value),match.Value);
        }
    }
}
