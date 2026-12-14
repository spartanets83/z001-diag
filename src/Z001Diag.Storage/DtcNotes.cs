using System.Text.Json;

namespace Z001Diag.Storage;

public sealed class DtcNotes(Locations paths)
{
    private record Note(string Code,string Text,string Source="user",string Status="experimental",string? Address=null);
    private string PathFor(string hex,string? address)
    {
        if (hex.Length!=6 || !hex.All(Uri.IsHexDigit)) throw new ArgumentException(nameof(hex));
        if (address != null && (address.Length != 6 || !address.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || !address[2..].All(Uri.IsHexDigit))) throw new ArgumentException(nameof(address));
        string prefix = address == null ? "" : address[2..].ToUpperInvariant() + "-";
        return Path.Combine(paths.Config,"additions","notes",prefix+hex.ToUpperInvariant()+".json");
    }
    public string? Get(string hex,Action? invalid=null,string? address=null)
    {
        string path=PathFor(hex,address);
        if (!File.Exists(path)) return null;
        try
        {
            var note=JsonSerializer.Deserialize<Note>(File.ReadAllText(path));
            if (note?.Code==hex && string.Equals(note.Address,address,StringComparison.OrdinalIgnoreCase) && note.Source=="user" && note.Text is {Length: <=4096}) return note.Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        invalid?.Invoke();
        return null;
    }
    public void Save(string hex,string text,string? address=null)
    {
        string path=PathFor(hex,address);
        if (text.Length>4096) throw new ArgumentException(nameof(text));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid()+".tmp";
        try
        {
            File.WriteAllText(tmp,JsonSerializer.Serialize(new Note(hex,text,Address:address)));
            File.Move(tmp,path,true);
        }
        finally { File.Delete(tmp); }
    }
}
