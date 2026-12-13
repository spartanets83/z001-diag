using System.Text.Json;

namespace Z001Diag.Storage;

public sealed class DtcNotes(Locations paths)
{
    private record Note(string Code,string Text,string Source="user",string Status="experimental");
    private string PathFor(string hex)
    {
        if (hex.Length!=6 || !hex.All(Uri.IsHexDigit)) throw new ArgumentException(nameof(hex));
        return Path.Combine(paths.Config,"additions","notes",hex.ToUpperInvariant()+".json");
    }
    public string? Get(string hex,Action? invalid=null)
    {
        string path=PathFor(hex);
        if (!File.Exists(path)) return null;
        try
        {
            var note=JsonSerializer.Deserialize<Note>(File.ReadAllText(path));
            if (note?.Code==hex && note.Source=="user" && note.Text is {Length: <=4096}) return note.Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        invalid?.Invoke();
        return null;
    }
    public void Save(string hex,string text)
    {
        string path=PathFor(hex);
        if (text.Length>4096) throw new ArgumentException(nameof(text));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+"."+Guid.NewGuid()+".tmp";
        try
        {
            File.WriteAllText(tmp,JsonSerializer.Serialize(new Note(hex,text)));
            File.Move(tmp,path,true);
        }
        finally { File.Delete(tmp); }
    }
}
