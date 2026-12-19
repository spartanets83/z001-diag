using System.Text;
using System.Text.Json.Nodes;

namespace Z001Diag.Core;

// З7-6: Geely/Volvo part and software numbers — 5 bytes BCD and a short ASCII suffix ("6608141739 A").
public static class PartNumbers
{
    public static string? Decode(ReadOnlySpan<byte> raw)
    {
        if (raw.Length is < 6 or > 8) return null;
        foreach (byte b in raw[..5]) if (b >> 4 > 9 || (b & 15) > 9) return null;
        foreach (byte b in raw[5..]) if (b is < 32 or > 126) return null;
        if (raw[..5].IndexOfAnyExcept((byte)0) < 0) return null;
        string suffix = Encoding.ASCII.GetString(raw[5..]).Trim();
        return suffix.Length == 0 ? Convert.ToHexString(raw[..5]) : Convert.ToHexString(raw[..5]) + " " + suffix;
    }

    /// <summary>A count byte followed by 8-byte numbers (F1AE, F12E).</summary>
    public static string? List(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 9 || raw[0] == 0 || raw.Length != 1 + raw[0] * 8) return null;
        var items = new List<string>();
        for (int i = 0; i < raw[0]; i++)
        {
            var chunk = raw.Slice(1 + i * 8, 8);
            if (chunk.IndexOfAnyExcept((byte)0) < 0) continue;
            if (Decode(chunk) is not { } number) return null;
            items.Add(number);
        }
        return items.Count == 0 ? null : string.Join(", ", items);
    }

    public static string? Text(JsonObject rules, string did, byte[] raw)
    {
        bool In(string key) => rules[key]?.AsArray().Any(n => n?.ToString() == did) == true;
        if (In("part_numbers")) return Decode(raw);
        if (In("part_lists")) return List(raw);
        return null;
    }

    /// <summary>False for an identifier that was never written: only 0x00, 0xFF or spaces.</summary>
    public static bool Written(string hex)
    {
        if (hex.Length == 0 || hex.Length % 2 != 0) return false;
        for (int i = 0; i < hex.Length; i += 2)
            if (hex.AsSpan(i, 2) is not ("00" or "FF" or "ff" or "20")) return true;
        return false;
    }
}
