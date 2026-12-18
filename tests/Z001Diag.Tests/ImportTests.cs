using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Z001Diag.Core;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class ImportTests
{
    [Fact]
    public void E24RejectArchive()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var token=TestContext.Current.CancellationToken;
            var data=new Catalog();
            var hazards=data.Hazards.ToArray();
            var safe=data.DriveSafe.ToArray();
            var library=new Library(Path.Combine(root.FullName,"sessions"));
            using var db=library.Create("sea",true);
            db.Finish("partial");
            using var json=new MemoryStream();
            new SessionProjection(db,data,true).WriteJson(json,data);
            string file=Path.Combine(root.FullName,"records.sqlite");
            PortableRecords.Write(file,[]);
            var records=File.ReadAllBytes(file);
            void Reject(string name,int flags=0,byte[]? replacement=null,byte[]? database=null,bool wrongHash=false)
            {
                using var stream=new MemoryStream();
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
                {
                    var manifest=new Manifest(1,[]);
                    void Add(string path,byte[] value,int attributes=0)
                    {
                        var entry=zip.CreateEntry(path);
                        entry.ExternalAttributes=attributes;
                        using var target=entry.Open();
                        target.Write(value);
                        manifest.Sha256[path]=wrongHash?"00":Convert.ToHexString(SHA256.HashData(value));
                    }
                    Add("session.json",replacement??json.ToArray());
                    Add("records.sqlite",database??records);
                    if(name!="")Add(name,"{}"u8.ToArray(),flags);
                    Add("manifest.json",JsonSerializer.SerializeToUtf8Bytes(manifest));
                }
                stream.Position=0;
                var error=Record.Exception(()=>SessionImport.Read(stream,library,data,token));
                Assert.True(error is InvalidDataException or JsonException or SqliteException,name+" "+error);
                Assert.Equal(db.Id,Assert.Single(library.List(_=>Assert.Fail())).Id);
                Assert.Single(Directory.GetDirectories(Path.Combine(root.FullName,"sessions")));
            }
            foreach(string entry in new[]{"../other","C:/records.sqlite","/tmp/file","\\\\remote\\file","..\\out",
                "session.json:ads","session.json.","SESSION.JSON","session.json","addons/signals.yaml","hazards.yaml",
                "drive_safe","adb/../records.sqlite","nested.zip"})Reject(entry);
            Reject("notes.md",unchecked((int)0xa1ff0000));
            Reject("notes.md",0x400);
            Reject("",replacement:"{}"u8.ToArray());
            Reject("",replacement:"{\"Format\":1,\"Format\":1}"u8.ToArray());
            Reject("",wrongHash:true);
            Reject("trace.jsonl");
            Reject("charge.jsonl");
            Reject("adb/media.json");
            using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString()))
            {
                connection.Open();
                using var cmd=connection.CreateCommand();
                cmd.CommandText="CREATE VIEW extra AS SELECT 1";
                cmd.ExecuteNonQuery();
            }
            Reject("",database:File.ReadAllBytes(file));
            Assert.Equal(hazards,data.Hazards);
            Assert.Equal(safe,data.DriveSafe);
            Assert.False(File.Exists(Path.Combine(root.FullName,"other")));
        }
        finally {root.Delete(true);}
    }
}
