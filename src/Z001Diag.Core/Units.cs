using System.Text.Json;

namespace Z001Diag.Core;

public static class Units
{
    private static readonly Dictionary<string,string[]> Labels=JsonSerializer.Deserialize<Dictionary<string,string[]>>(
        typeof(Units).Assembly.GetManifestResourceStream("Z001Diag.Core.Units.json")!)!;

    public static string Format(string? symbol,bool russian)
    {
        var key=symbol?.Trim()??"";
        return Labels.TryGetValue(key,out var pair)?pair[russian?0:1]:key;
    }
}
