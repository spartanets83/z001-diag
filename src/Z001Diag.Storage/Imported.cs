using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Z001Diag.Storage;

public sealed partial class Session
{
    public void MarkImported(DateTime started,string level,string? notes)
    {
        Execute("CREATE TABLE imported(level TEXT NOT NULL,notes TEXT)");
        Execute("INSERT INTO imported VALUES($p0,$p1)",level,notes??"");
        Execute("UPDATE sessions SET start=$p0",started.ToUniversalTime().ToString("O"));
    }

    internal bool HasImport()
    {
        using var cmd=Command("SELECT count(*) FROM sqlite_schema WHERE type='table' AND name='imported'");
        return Convert.ToInt32(cmd.ExecuteScalar())!=0;
    }

    public string? ImportedNotes()
    {
        if(!HasImport())return null;
        using var cmd=Command("SELECT notes FROM imported");
        return cmd.ExecuteScalar() as string;
    }
}

public static partial class PortableRecords
{
    public static IEnumerable<Sample> Read(string path)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private}.ToString());
        db.Open();
        db.EnableExtensions(false);
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA mmap_size=0; PRAGMA cell_size_check=ON;";
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT type,name,sql FROM sqlite_schema LIMIT 2";
        using(var schema=cmd.ExecuteReader())
        {
            if(!schema.Read() || schema.GetString(0)!="table" || schema.GetString(1)!="samples" ||
                schema.GetString(2)!=Schema || schema.Read())throw new InvalidDataException("records.sqlite");
        }
        cmd.CommandText="PRAGMA quick_check(1)";
        if((string?)cmd.ExecuteScalar()!="ok")throw new InvalidDataException("records.sqlite");
        cmd.CommandText="SELECT seq,utc,ms,parameter,value,unit,raw,status FROM samples ORDER BY seq LIMIT 2000001";
        using var rows=cmd.ExecuteReader();
        int seq=0;
        string Text(int column,int max)
        {
            if(rows.GetFieldType(column)!=typeof(string) || rows.GetBytes(column,0,null,0,0)>max*4L)
                throw new InvalidDataException("samples");
            var value=rows.GetString(column);
            return value.Length<=max && !value.Contains('\0')?value:throw new InvalidDataException("samples");
        }
        while(rows.Read())
        {
            if(++seq>2000000 || rows.GetInt64(0)!=seq || rows.GetFieldType(2)!=typeof(long) ||
                rows.GetInt64(2)<0)throw new InvalidDataException("samples");
            var raw=Text(6,131072);
            if(raw.Length%2!=0 || !raw.All(Uri.IsHexDigit))throw new InvalidDataException("samples");
            yield return new(DateTime.ParseExact(Text(1,40),"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind),
                rows.GetInt64(2),Text(3,128),Text(4,131072),Text(5,128),raw,Text(7,128));
        }
    }
}
