using System.Text.Json;

namespace Z001Diag.Storage;

public sealed partial class Session
{
    public void SaveMultimedia<T>(T media)
    {
        Execute("CREATE TABLE IF NOT EXISTS multimedia(id INTEGER PRIMARY KEY, body TEXT NOT NULL)");
        Execute("INSERT INTO multimedia(body) VALUES($p0)",JsonSerializer.Serialize(media));
    }
    public T? LatestMultimedia<T>() where T:class
    {
        using var cmd=Command("SELECT count(*) FROM sqlite_master WHERE name='multimedia'");
        return Convert.ToInt32(cmd.ExecuteScalar())==0?null:Fetch<T>("SELECT body FROM multimedia ORDER BY id DESC LIMIT 1").SingleOrDefault();
    }
}
