using System.Text.Json;

namespace Z001Diag.Storage;

public record StoredResponse(string Request, DateTime At, byte[] Raw, string? Issue,int CheckId);

public sealed partial class Session
{
    private bool legacy;
    private const string CheckSchema="""
        PRAGMA user_version=2;
        CREATE TABLE checks(id INTEGER PRIMARY KEY, vin TEXT, profile TEXT, started TEXT, ended TEXT,
            state TEXT, data_version TEXT, body TEXT);
        CREATE TABLE checked_modules(check_id INTEGER REFERENCES checks(id), address TEXT, body TEXT,
            PRIMARY KEY(check_id,address));
        CREATE TABLE dtc_codes(check_id INTEGER REFERENCES checks(id),address TEXT,code TEXT,body TEXT,
            PRIMARY KEY(check_id,address,code));
        CREATE TABLE dtc_details(check_id INTEGER REFERENCES checks(id),address TEXT,code TEXT,body TEXT,
            PRIMARY KEY(check_id,address,code));
        CREATE TABLE dtc_responses(id INTEGER PRIMARY KEY,check_id INTEGER REFERENCES checks(id),address TEXT,
            request TEXT,utc TEXT,raw BLOB,nrc INTEGER,nack INTEGER,issue TEXT);
        CREATE TABLE dtc_support(address TEXT,sub INTEGER,nrc INTEGER,PRIMARY KEY(address,sub));
        """;

    public int BeginCheck(string vin,string profile)
    {
        if (legacy) throw new InvalidDataException("Read-only legacy session");
        using var cmd=Command("""
            INSERT INTO checks(vin,profile,started,state,data_version) VALUES($p0,$p1,$p2,'active','1')
            RETURNING id
            """,vin,profile,DateTime.UtcNow.ToString("O"));
        return checked((int)(long)cmd.ExecuteScalar()!);
    }

    public void SaveResponse(int id,string address,string request,DateTime utc,byte[] raw,byte? nrc,byte? nack,string? issue)
    {
        using var tx=db.BeginTransaction();
        using var cmd=Command("""
            INSERT INTO dtc_responses(check_id,address,request,utc,raw,nrc,nack,issue)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
            """,id,address,request,utc.ToString("O"),raw,(object?)nrc??DBNull.Value,
            (object?)nack??DBNull.Value,(object?)issue??DBNull.Value);
        cmd.Transaction=tx;
        cmd.ExecuteNonQuery();
        if (nrc is 0x11 or 0x12 && request.StartsWith("19",StringComparison.Ordinal))
        {
            using var support=Command("INSERT OR REPLACE INTO dtc_support VALUES($p0,$p1,$p2)",
                address,Convert.ToByte(request.Substring(2,2),16),nrc.Value);
            support.Transaction=tx;
            support.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void SaveCheck<T>(int id,T check,string state,string? address=null,object? module=null,
        IEnumerable<(string Code,object Value)>? codes=null)
    {
        using var tx=db.BeginTransaction();
        void Run(string sql,params object[] args)
        {
            using var cmd=Command(sql,args);
            cmd.Transaction=tx;
            cmd.ExecuteNonQuery();
        }
        if (address!=null && module!=null)
        {
            Run("INSERT OR REPLACE INTO checked_modules VALUES($p0,$p1,$p2)",id,address,JsonSerializer.Serialize(module));
            foreach (var code in codes??[])
                Run("INSERT OR REPLACE INTO dtc_codes VALUES($p0,$p1,$p2,$p3)",id,address,code.Code,JsonSerializer.Serialize(code.Value));
        }
        Run("UPDATE checks SET body=$p1,state=$p2,ended=CASE WHEN $p2!='active' THEN $p3 END WHERE id=$p0",
            id,JsonSerializer.Serialize(check),state,DateTime.UtcNow.ToString("O"));
        tx.Commit();
    }

    public void SaveDetails<T>(int id,string address,string code,T value) =>
        Execute("INSERT OR REPLACE INTO dtc_details VALUES($p0,$p1,$p2,$p3)",id,address,code,JsonSerializer.Serialize(value));

    public List<StoredResponse> Responses(int checkId,string address)
    {
        List<StoredResponse> result=[];
        if(legacy)return result;
        using var command=Command("""
            SELECT request,utc,raw,issue FROM dtc_responses
            WHERE check_id=$p0 AND address=$p1 ORDER BY id
            """,checkId,address);
        using var rows=command.ExecuteReader();
        while(rows.Read())
            result.Add(new(rows.GetString(0),DateTime.ParseExact(rows.GetString(1),"O",
                System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind),
                (byte[])rows[2],rows.IsDBNull(3)?null:rows.GetString(3),checkId));
        return result;
    }

    public List<T> Checks<T>()=>legacy?[]:Fetch<T>("SELECT body FROM checks WHERE body IS NOT NULL ORDER BY id DESC");
    public List<T> Details<T>(int id)=>legacy?[]:Fetch<T>("SELECT body FROM dtc_details WHERE check_id=$p0",id);
}
