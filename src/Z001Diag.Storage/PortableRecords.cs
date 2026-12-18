using Microsoft.Data.Sqlite;

namespace Z001Diag.Storage;

public static partial class PortableRecords
{
    private const string Schema="CREATE TABLE samples(seq INTEGER PRIMARY KEY,utc TEXT NOT NULL,ms INTEGER NOT NULL,parameter TEXT NOT NULL,value TEXT NOT NULL,unit TEXT NOT NULL,raw TEXT NOT NULL,status TEXT NOT NULL)";
    public static void Write(string path,IEnumerable<Sample> samples)
    {
        using(File.Open(path,FileMode.CreateNew)){}
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText=Schema;
        cmd.ExecuteNonQuery();
        using var tx=db.BeginTransaction();
        cmd.Transaction=tx;
        cmd.CommandText="INSERT INTO samples(utc,ms,parameter,value,unit,raw,status) VALUES($t,$m,$p,$v,$u,$r,$s)";
        foreach(var name in new[]{"$t","$m","$p","$v","$u","$r","$s"})
            cmd.Parameters.Add(name,name=="$m"?SqliteType.Integer:SqliteType.Text);
        cmd.Prepare();
        foreach(var sample in samples)
        {
            var p=cmd.Parameters;
            p[0].Value=sample.At.ToUniversalTime().ToString("O");
            p[1].Value=sample.Milliseconds;
            p[2].Value=sample.Parameter;
            p[3].Value=sample.Value;
            p[4].Value=sample.Unit;
            p[5].Value=sample.Raw;
            p[6].Value=sample.Status;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
