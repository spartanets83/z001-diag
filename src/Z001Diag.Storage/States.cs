using System.Text.Json;

namespace Z001Diag.Storage;

public sealed partial class Session
{
    // rc.11: what the battery module answered in one state of the car (parked, ready, charging).
    public void SaveState<T>(T value)
    {
        Execute("CREATE TABLE IF NOT EXISTS states(id INTEGER PRIMARY KEY, body TEXT NOT NULL)");
        Execute("INSERT INTO states(body) VALUES($p0)",JsonSerializer.Serialize(value));
    }

    public List<T> States<T>()
    {
        using var cmd=Command("SELECT count(*) FROM sqlite_master WHERE name='states'");
        return Convert.ToInt32(cmd.ExecuteScalar())==0?[]:Fetch<T>("SELECT body FROM states ORDER BY id");
    }
}
