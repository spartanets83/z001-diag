using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serilog;
using System.IO.Compression;
using System.Text.Json;

namespace Z001Diag.Storage;

public sealed record Locations(string Config, string Sessions, bool Portable)
{
    public static Locations Resolve(string? custom = null, string? application = null)
    {
        application ??= AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(application, "portable.flag")))
            return new(application, Path.Combine(application, "sessions"), true);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (docs.Length == 0) docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            OperatingSystem.IsWindows() ? "Z001Diag" : "z001diag"),
            string.IsNullOrWhiteSpace(custom) ? Path.Combine(docs, "Z001Diag") : Path.GetFullPath(custom), false);
    }

    private string Settings => Path.Combine(Config, "settings.json");
    public T Load<T>(Action warning) where T : new()
    {
        try { if (File.Exists(Settings)) return JsonSerializer.Deserialize<T>(File.ReadAllText(Settings)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { warning(); }
        return new();
    }

    public void Save<T>(T value)
    {
        Directory.CreateDirectory(Config);
        File.WriteAllText(Settings + ".tmp", JsonSerializer.Serialize(value));
        File.Move(Settings + ".tmp", Settings, true);
    }
}

public enum Event { Started, Connected, Closed, FileError, Failed, Interrupted }

public sealed class AppLog : IDisposable
{
    private readonly ILoggerFactory factory;
    public string Folder { get; }
    public AppLog(string config, int bytes = 10 * 1024 * 1024)
    {
        Folder = Directory.CreateDirectory(Path.Combine(config, "logs")).FullName;
        var sink = new LoggerConfiguration().WriteTo.File(Path.Combine(Folder, "diag.log"),
            fileSizeLimitBytes: bytes, rollOnFileSizeLimit: true, retainedFileCountLimit: 10).CreateLogger();
        factory = LoggerFactory.Create(b => b.AddSerilog(sink, dispose: true));
    }

    // Only closed event codes, masked identifiers, exception types and code locations may enter this log.
    // Exception messages are never written: they may carry paths, addresses or vehicle data.
    public static string Mask(string? id) => id is { Length: > 6 } ? id[..3] + new string('*', id.Length - 6) + id[^3..] : "***";
    public void Write(Event code, Exception? error = null, string? identifier = null) =>
        factory.CreateLogger<AppLog>().Log(error == null ? LogLevel.Information : LogLevel.Error,
            "{Code} {Identifier} {Error} {HResult} {Stack}", code, Mask(identifier), error == null ? null : TypeName(error),
            error?.HResult, error == null ? null : Stack(error));

    private static readonly System.Text.RegularExpressions.Regex TypePattern = new(@"^[A-Za-z_][A-Za-z0-9_.`+]{0,200}Exception$");
    private static readonly System.Text.RegularExpressions.Regex StackPattern = new(@"^[A-Za-z0-9_.`+<>:;~|]{1,8000}$");
    private static string Clean(string? text) => new((text ?? "?").Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '`' or '+' or '<' or '>' ? c : '_').ToArray());
    public static string TypeName(Exception error) => Clean(error.GetType().FullName);

    /// <summary>Frames as Type.Method:line separated by ';', inner exceptions after '~'. No spaces, no messages, no paths.</summary>
    public static string Stack(Exception error)
    {
        var parts = new List<string>();
        for (var current = error; current != null && parts.Count < 4; current = current.InnerException)
        {
            var frames = new System.Diagnostics.StackTrace(current, true).GetFrames()
                .Where(f => f.GetMethod() != null).Take(40)
                .Select(f => Clean(f.GetMethod()!.DeclaringType?.FullName) + "." + Clean(f.GetMethod()!.Name) +
                    (f.GetFileLineNumber() > 0 ? ":" + f.GetFileLineNumber() : ""));
            parts.Add((parts.Count == 0 ? "" : TypeName(current) + "|") + string.Join(";", frames));
        }
        string text = string.Join("~", parts);
        return text.Length == 0 ? "-" : text.Length > 8000 ? text[..8000] : text;
    }

    /// <summary>Short place of failure for the user: type and the first frame of our own code.</summary>
    public static string Summary(Exception error)
    {
        var frame = new System.Diagnostics.StackTrace(error, true).GetFrames()
            .FirstOrDefault(f => f.GetMethod()?.DeclaringType?.FullName?.StartsWith("Z001Diag", StringComparison.Ordinal) == true);
        string place = frame == null ? "" : " · " + Clean(frame.GetMethod()!.DeclaringType!.Name) + "." + Clean(frame.GetMethod()!.Name) +
            (frame.GetFileLineNumber() > 0 ? ":" + frame.GetFileLineNumber() : "");
        return error.GetType().Name + place;
    }

    public void Bundle(string destination)
    {
        using var archive=ZipFile.Open(destination,ZipArchiveMode.Create);
        AddLogs(archive);
    }

    public void AddLogs(ZipArchive archive)
    {
        int index=0;
        foreach(string path in Directory.GetFiles(Folder,"diag*.log").OrderByDescending(File.GetLastWriteTimeUtc).Take(10))
        {
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
            using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            using var reader=new StreamReader(input,new System.Text.UTF8Encoding(false,true));
            using var writer=new StreamWriter(archive.CreateEntry($"logs/diag-{++index:D2}.log").Open());
            try
            {
                while(reader.ReadLine() is {} line)
                {
                    var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Trim('"')).ToArray();
                    int code=Array.FindIndex(parts,p=>Enum.TryParse<Event>(p,out var e) && Enum.IsDefined(e) && p==e.ToString());
                    if(code<0)continue;
                    string? error=parts.Skip(code+1).FirstOrDefault(p=>TypePattern.IsMatch(p));
                    string? stack=error==null?null:parts.Skip(code+1).SkipWhile(p=>p!=error).Skip(1)
                        .FirstOrDefault(p=>p!=error && StackPattern.IsMatch(p) && !p.All(c=>char.IsAsciiDigit(c) || c=='-') && p.Contains('.'));
                    var time=code>=2 && DateTime.TryParseExact(parts[0]+" "+parts[1],"yyyy-MM-dd HH:mm:ss.fff",
                        System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var at)?
                        at.ToString("O"):"";
                    string mask=parts.Length>code+1 && parts[code+1].Length==17 && parts[code+1].AsSpan(3,11).IndexOfAnyExcept('*')<0 &&
                        parts[code+1][..3].All(char.IsAsciiLetterOrDigit)?parts[code+1][..3]+"**************":"***";
                    writer.WriteLine($"{time} {parts[code]} {mask} {error} {stack}".TrimEnd());
                }
            }
            catch(System.Text.DecoderFallbackException){writer.WriteLine("Invalid UTF-8");}
        }
    }
    public void Dispose() => factory.Dispose();
}

public sealed record Summary(Guid Id, string Vin, string Profile, bool Demo, DateTime Started, string State,bool Imported=false);

public sealed class Library(string root)
{
    public string Folder(Guid id) => Path.Combine(root, id.ToString("N"));
    public string Trace(Guid id) => Path.Combine(Folder(id), "trace.jsonl");
    public Session Create(string profile, bool demo)
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Folder(id));
        File.WriteAllText(Path.Combine(Folder(id),"z001.session"),id.ToString("N"));
        return new Session(Folder(id), id, profile, demo);
    }
    public Session Open(Guid id) => new(Folder(id), id);
    public IEnumerable<Summary> List(Action<Exception> warning)
    {
        if (!Directory.Exists(root)) return [];
        List<Summary> items = [];
        string[] paths;
        try { paths = Directory.GetDirectories(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warning(e); return []; }
        foreach (var path in paths)
        {
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out var id)) continue;
            try
            {
                using var session = Open(id);
                items.Add(session.Header());
            }
            catch (Exception e) when (e is SqliteException or IOException or InvalidDataException or FormatException or InvalidCastException)
            { warning(e); }
        }
        return items.OrderByDescending(x => x.Started);
    }

    public void Delete(Guid id)
    {
        using (var session = Open(id)) session.Header();
        foreach (string file in new[] { "records.sqlite", "records.sqlite-wal", "records.sqlite-shm", "trace.jsonl", "z001.session" })
            File.Delete(Path.Combine(Folder(id), file));
        Directory.Delete(Folder(id));
    }
}

public sealed partial class Session : IDisposable
{
    public Guid Id { get; }
    private readonly SqliteConnection db;
    internal Session(string folder, Guid id, string? profile = null, bool demo = false)
    {
        Id = id;
        db = new(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "records.sqlite"),
            Mode = profile == null ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        try
        {
            db.Open();
            if (profile == null)
            {
                using var version = Command("PRAGMA user_version");
                legacy = (long)version.ExecuteScalar()! switch { 1=>true, 2=>false, _=>throw new InvalidDataException() };
                return;
            }
            Execute("""
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=FULL;
                PRAGMA foreign_keys=ON;
                PRAGMA user_version=2;
                CREATE TABLE sessions(id TEXT PRIMARY KEY, vin TEXT, profile TEXT, demo INTEGER, start TEXT,
                    finish TEXT, state TEXT, version TEXT, data_version TEXT);
                CREATE TABLE operations(op INTEGER PRIMARY KEY, position INTEGER, state TEXT);
                CREATE TABLE modules(address TEXT PRIMARY KEY, body TEXT);
                CREATE TABLE readings(op INTEGER REFERENCES operations, address TEXT, did TEXT, utc TEXT,
                    raw BLOB, body TEXT, PRIMARY KEY(op,address,did));
                CREATE TABLE passports(id INTEGER PRIMARY KEY, body TEXT);
                INSERT INTO sessions VALUES($p0,'',$p1,$p2,$p3,NULL,'active',$p4,'1');
                """, id.ToString("N"), profile, demo, DateTime.UtcNow.ToString("O"), typeof(Session).Assembly.GetName().Version!.ToString());
            Execute(CheckSchema);
        }
        catch { db.Dispose(); throw; }
    }

    private SqliteCommand Command(string sql, params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i]);
        return cmd;
    }
    private void Execute(string sql, params object[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }

    public Summary Header()
    {
        using var cmd = Command("SELECT id,vin,profile,demo,start,state FROM sessions");
        using var row = cmd.ExecuteReader();
        if (!row.Read() || row.GetString(0) != Id.ToString("N")) throw new InvalidDataException();
        return new(Id, row.GetString(1), row.GetString(2), row.GetBoolean(3), row.GetDateTime(4),
            row.GetString(5) == "active" ? "interrupted" : row.GetString(5),HasImport());
    }
    public void Identify(string vin, string profile) => Execute("UPDATE sessions SET vin=$p0,profile=$p1", vin, profile);
    public void Module<T>(string address, T module) =>
        Execute("INSERT OR REPLACE INTO modules VALUES($p0,$p1)", address, JsonSerializer.Serialize(module));

    public void Reading<T>(int op, int position, string address, string did, byte[] raw, T value)
    {
        using var tx = db.BeginTransaction();
        using var cmd = Command("""
            INSERT INTO operations VALUES($p0,$p1,'active') ON CONFLICT(op) DO UPDATE SET position=excluded.position;
            INSERT INTO readings VALUES($p0,$p2,$p3,$p4,$p5,$p6)
            ON CONFLICT(op,address,did) DO UPDATE SET utc=excluded.utc, raw=excluded.raw, body=excluded.body;
            """, op, position, address, did, DateTime.UtcNow.ToString("O"), raw, JsonSerializer.Serialize(value));
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public void Passport<T>(T passport) => Execute("INSERT OR REPLACE INTO passports VALUES(1,$p0)", JsonSerializer.Serialize(passport));
    public void Finish(string state) => Execute("UPDATE sessions SET finish=$p0,state=$p1; UPDATE operations SET state=$p1 WHERE state='active'",
        DateTime.UtcNow.ToString("O"), state);

    public List<T> Modules<T>() => Fetch<T>("SELECT body FROM modules ORDER BY address");
    public List<T> Readings<T>() => Fetch<T>("SELECT body FROM readings ORDER BY rowid");
    public T? Passport<T>() => Fetch<T>("SELECT body FROM passports").SingleOrDefault();
    private List<T> Fetch<T>(string sql,params object[] args)
    {
        using var cmd = Command(sql,args);
        using var reader = cmd.ExecuteReader();
        List<T> rows = [];
        while (reader.Read()) rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(0)) ?? throw new InvalidDataException());
        return rows;
    }
    public void Dispose() => db.Dispose();
}
