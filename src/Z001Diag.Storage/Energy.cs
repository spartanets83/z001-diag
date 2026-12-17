using System.Text.Json;

namespace Z001Diag.Storage;

public sealed partial class Session
{
    public void AppendCharge<T>(Guid id,T point)
    {
        Execute("CREATE TABLE IF NOT EXISTS charging(seq INTEGER PRIMARY KEY, recording TEXT NOT NULL, body TEXT NOT NULL)");
        Execute("INSERT INTO charging(recording,body) VALUES($p0,$p1)",id.ToString("N"),JsonSerializer.Serialize(point));
    }

    public List<T> ChargePoints<T>(Guid id)
    {
        using var cmd=Command("SELECT count(*) FROM sqlite_master WHERE name='charging'");
        if(Convert.ToInt32(cmd.ExecuteScalar())==0)return [];
        return Fetch<T>("SELECT body FROM charging WHERE recording=$p0 ORDER BY seq",id.ToString("N"));
    }
}
