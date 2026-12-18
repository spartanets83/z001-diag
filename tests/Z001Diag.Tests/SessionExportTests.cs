using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Json.Schema;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class SessionExportTests
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()
        {
            yield return new("02:00:00:11:22:33","ENET 02-00-00-11-22-33",true,true,
                new(IPAddress.Parse("169.254.5.7"),IPAddress.Parse("255.255.0.0")));
        }
    }
    private static string Read(ZipArchive archive,string name)
    {
        using var reader=new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
    [Fact]
    public void OfflineSupport()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            using var log=new AppLog(root.FullName);
            log.Write(Event.Failed,new InvalidDataException(PrivacyTests.Input));
            File.WriteAllBytes(Path.Combine(log.Folder,"diag-corrupt.log"),[255,255,255]);
            using var output=new MemoryStream();
            SessionProjection.Support(output,new(),new Cards(),log);
            using var zip=new ZipArchive(output,ZipArchiveMode.Read);
            var system=Read(zip,"system.json");
            Assert.Contains("169.254.5.7",system);
            Assert.Contains("ENET",system);
            Assert.Contains("Ready",system);
            var text=string.Join("",zip.Entries.Select(e=>Read(zip,e.FullName)));
            Assert.Contains("Failed",text);
            Assert.Contains("Invalid UTF-8",text);
            PrivacyTests.Clean(text);
        }
        finally {root.Delete(true);}
    }

    [Theory]
    [InlineData(Disclosure.Masked)]
    [InlineData(Disclosure.Anonymous)]
    [InlineData(Disclosure.Full)]
    public void E24Export(Disclosure level)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var data=new Catalog();
            var library=new Library(root.FullName);
            using var db=library.Create("sea",true);
            const string vin="XXX001AW0RS000827";
            const string serial="SERIAL-472003";
            db.Identify(vin,"sea");
            var now=DateTime.UtcNow;
            var raw=Convert.ToHexString(Encoding.ASCII.GetBytes(serial));
            var field=new Field("0x1001","F18C",raw,serial,now,"experimental");
            db.Reading(1,1,field.Address,field.Did,Convert.FromHexString(raw),field);
            db.Record([new(now,1,"speed","=2+3","km/h","00","Value"),new(now,2,"@",serial,"",raw,"event")]);
            db.Finish("complete");
            var peer=new IPEndPoint(IPAddress.Loopback,13400);
            string path=library.Trace(db.Id);
            using(var writer=new TraceWriter(path,peer.Address,peer.Address,0xe80,"sea",true))
                writer.Frame(false,new(4,[..Encoding.ASCII.GetBytes(vin),16,1,1,2,3,4,5,6,7,8,9,10,11,12,0]),peer,true);
            var projection=new SessionProjection(db,data,true,level,source:new(path));
            byte[] Export(string format)
            {
                using var stream=new MemoryStream();
                projection.Export(stream,format,db,data);
                return stream.ToArray();
            }
            var csv=Encoding.UTF8.GetString(Export("csv"));
            Assert.Contains("'=2+3",csv);
            var pcap=Export("pcapng");
            Assert.Equal(101,BitConverter.ToUInt16(pcap,36));
            int size=BitConverter.ToInt32(pcap,68);
            var frame=DoipFrame.Decode(pcap.AsSpan(76+28,size-28));
            Assert.Equal(4,frame.Type);
            Assert.Equal(32,frame.Payload.Length);
            Assert.Equal(level==Disclosure.Full,frame.Payload[19]!=0);
            var json=Encoding.UTF8.GetString(Export("json"));
            using var schema=typeof(Catalog).Assembly.GetManifestResourceStream("schema/session.json")!;
            using var reader=new StreamReader(schema);
            Assert.True(JsonSchema.FromText(reader.ReadToEnd()).Evaluate(JsonDocument.Parse(json).RootElement).IsValid);
            using var zip=new ZipArchive(new MemoryStream(Export("zip")),ZipArchiveMode.Read);
            Assert.Equal(json,Read(zip,"session.json"));
            Assert.Equal(Encoding.UTF8.GetString(Export("jsonl")),Read(zip,"trace.jsonl"));
            Assert.NotNull(zip.GetEntry("records.sqlite"));
            Assert.NotNull(zip.GetEntry("manifest.json"));
            string all=csv+Convert.ToHexString(pcap)+string.Join("",zip.Entries.Select(e=>Read(zip,e.FullName)));
            if(level!=Disclosure.Full)
            {
                PrivacyTests.Clean(all);
                Assert.DoesNotContain(serial,all);
                Assert.DoesNotContain(raw,all);
                Assert.DoesNotContain(Convert.ToHexString(Encoding.ASCII.GetBytes(vin)),all);
            }
            else Assert.Contains(serial,all);
            using var saved=new MemoryStream(Export("zip"));
            var id=SessionImport.Read(saved,library,data,TestContext.Current.CancellationToken);
            Assert.NotEqual(db.Id,id);
            using var opened=library.Open(id);
            Assert.True(opened.Header().Imported);
            Assert.Equal(2,opened.Samples().Count());
            Assert.Equal(projection.Data.Fields,opened.Readings<Field>());
            Assert.Throws<NotSupportedException>(()=>projection.Export(new MemoryStream([],false),"json",db,data));
        }
        finally {root.Delete(true);}
    }
}
