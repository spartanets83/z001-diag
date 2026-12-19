using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Z001Diag.Storage;

public record Sample(DateTime At,long Milliseconds,string Parameter,string Value,string Unit,string Raw,string Status);
public sealed partial class Session
{
    private void EnsureSamples() => Execute("""
        CREATE TABLE IF NOT EXISTS samples (
          seq INTEGER PRIMARY KEY, utc TEXT NOT NULL, ms INTEGER NOT NULL,
          parameter TEXT NOT NULL, value TEXT NOT NULL, unit TEXT NOT NULL, raw TEXT NOT NULL, status TEXT NOT NULL);
        """);

    public long LastSample()
    {
        EnsureSamples();
        using var cmd=Command("SELECT coalesce(max(seq),0) FROM samples");
        return (long)cmd.ExecuteScalar()!;
    }
    public void Record(IEnumerable<Sample> batch,long? expectedLast=null)
    {
        EnsureSamples();
        using var tx=db.BeginTransaction();
        if(expectedLast!=null)
        {
            using var last=Command("SELECT coalesce(max(seq),0) FROM samples");
            last.Transaction=tx;
            if((long)last.ExecuteScalar()! != expectedLast)throw new InvalidOperationException("Recording position changed");
        }
        foreach (var item in batch)
        {
            using var cmd=Command("INSERT INTO samples(utc,ms,parameter,value,unit,raw,status) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)",
                item.At.ToUniversalTime().ToString("O"),item.Milliseconds,item.Parameter,item.Value,item.Unit,item.Raw,item.Status);
            cmd.Transaction=tx;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IEnumerable<Sample> Samples(int offset=0,int limit=-1)
    {
        using var probe=Command("SELECT count(*) FROM sqlite_master WHERE name='samples'");
        if (Convert.ToInt32(probe.ExecuteScalar())==0) yield break;
        using var cmd=Command("SELECT utc,ms,parameter,value,unit,raw,status FROM samples ORDER BY seq LIMIT $p0 OFFSET $p1",limit,offset);
        using var rows=cmd.ExecuteReader();
        while (rows.Read())
            yield return new(DateTime.Parse(rows.GetString(0),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind),
                rows.GetInt64(1),rows.GetString(2),rows.GetString(3),rows.GetString(4),rows.GetString(5),rows.GetString(6));
    }

    public void ExportCsv(TextWriter output,Func<Sample,Sample>? project=null)
    {
        static string Cell(string text)
        {
            if (text.TrimStart() is ['=' or '@' or '+' or '-', ..] && !decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out _))
                text="'"+text;
            return "\"" + text.Replace("\"","\"\"") + "\"";
        }
        output.WriteLine("utc,ms,parameter,value,unit,raw,status");
        foreach (var r in Samples().Select(s=>project?.Invoke(s)??s))
            output.WriteLine($"{r.At:O},{r.Milliseconds},{Cell(r.Parameter)},{Cell(r.Value)},{Cell(r.Unit)},{Cell(r.Raw)},{Cell(r.Status)}");
    }
}
