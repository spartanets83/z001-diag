using System.Net;
using System.Text;
using System.Text.Json;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class ProjectionTests
{
    [Theory]
    [InlineData(Disclosure.Full)]
    [InlineData(Disclosure.Masked)]
    [InlineData(Disclosure.Anonymous)]
    public async Task E22Projection(Disclosure level)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            const string vin="XXX001AW0RS000015",serial="4738291625";
            var library=new Library(root.FullName);
            using var db=library.Create("sea",true);
            db.Identify(vin,"sea");
            var catalog=new Catalog();
            var at=DateTime.UtcNow;
            var peer=new IPEndPoint(IPAddress.Loopback,13400);
            var path=library.Trace(db.Id);
            byte[] secret=Encoding.ASCII.GetBytes(serial);
            byte[] technical=[0x9f,0x03,..secret,..Convert.FromHexString(serial),..Encoding.ASCII.GetBytes(vin),
                ..Encoding.ASCII.GetBytes(Convert.ToHexString(secret)),0xef];
            using(var log=new TraceWriter(path,peer.Address,peer.Address,0xe80,"sea"))
            {
                log.Frame(false,new(4,[..Encoding.ASCII.GetBytes(vin),16,1,1,2,3,4,5,6,7,8,9,10,11,12,0]),peer,true);
                log.Operation(true);
                foreach(var (did,bytes) in new (ushort,byte[])[]{(0xABCD,technical),(0xf190,Encoding.ASCII.GetBytes(vin)),(0xf18c,secret)})
                {
                    await Task.Delay(55,TestContext.Current.CancellationToken);
                    log.Frame(true,ReadRequest.Identifiers(did).ToFrame(0xe80,0x1001),peer,false);
                    log.Frame(false,DoipFrame.Addressed(0x8001,0x1001,0xe80,[0x62,(byte)(did>>8),(byte)did,..bytes]),peer,false);
                    var field=new Field("0x1001",did.ToString("X4"),Convert.ToHexString(bytes),
                        did==0xABCD?Convert.ToHexString(bytes):Encoding.ASCII.GetString(bytes),at,"experimental");
                    db.Reading(1,1,field.Address,field.Did,bytes,field);
                }
                log.Operation(false);
            }
            var trace=new TraceFile(path);
            var id=db.BeginCheck(vin,"sea");
            db.SaveCheck(id,new FaultCheck(id,vin,"sea",at),"complete");
            db.SaveDetails(id,"0x1001","C10087",new FaultDetails("0x1001","C10087",
                [new(1,"ABCD",Convert.ToHexString(technical),Value:serial)],[],null,[]));
            db.SaveEnergy(new EnergyRecord(new(at,new(){["test"]=new("test","0x1001","ABCD",
                Convert.ToHexString(technical),at,"test","Value","V",400,Text:serial)}),
                new(null,null,[],[],[new("test",Grade.Normal,400,"V","","")]),"NCM",null,null,Guid.NewGuid(),null,[],false));
            var entry=new MediaEntry("errors","logcat",at,PrivacyTests.Input.Replace("TEST2",serial),null);
            db.SaveMultimedia(new MediaData(new(at,[entry],[entry],false),
                [new("SOC_DHU",0,"%",60,at,"formula",null,null,[new("stderr","adbNoData",entry.Value!,false)],false)]));
            var defaults=new SessionProjection(db,catalog,true);
            Assert.Equal(Disclosure.Masked,defaults.Data.Level);
            Assert.Empty(defaults.Data.Media!.Report.Events);
            Assert.Throws<OperationCanceledException>(()=>new SessionProjection(db,catalog,true,logs:MediaLogs.Cancel));
            var view=new SessionProjection(db,catalog,true,level,MediaLogs.Confirmed,trace);
            Assert.Equal(400,view.Data.Battery!.Snapshot.Number("test"));
            Assert.Single(Assert.Single(view.Data.Checks).Details);
            var json=JsonSerializer.Serialize(view.Data);
            string target=Path.Combine(root.FullName,"out.jsonl");
            using(var writer=File.CreateText(target))view.WriteTrace(writer);
            var output=new TraceFile(target);
            Assert.Empty(output.Audit(catalog.Hazards));
            var before=trace.Records.Where(r=>r["wire"]!=null).ToArray();
            var after=output.Records.Where(r=>r["wire"]!=null).ToArray();
            Assert.Equal(before.Select(r=>r["wire"]!.ToString().Length),after.Select(r=>r["wire"]!.ToString().Length));
            var sample=view.Project(new Sample(at,10,"test",serial,"",Convert.ToHexString(secret),"Value"));
            if(level==Disclosure.Full)
            {
                Assert.Contains(vin,json);
                Assert.Equal(serial,sample.Value);
                Assert.Equal(before[1]["wire"]!.ToString(),after[1]["wire"]!.ToString());
                Assert.Equal(technical,Convert.FromHexString(view.Data.Fields[0].Raw));
                return;
            }
            Assert.Equal(level.ToString(),output.Header["disclosure"]!.ToString());
            var all=json+File.ReadAllText(target)+sample.Raw+sample.Value;
            PrivacyTests.Clean(all);
            foreach(var mark in new[]{serial,vin})
            {
                Assert.DoesNotContain(mark,all);
                Assert.DoesNotContain(Convert.ToHexString(Encoding.ASCII.GetBytes(mark)),all);
                Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes(mark)),all);
            }
            Assert.DoesNotContain("0102030405060708090A0B0C",all);
            Assert.Contains(serial,db.Readings<Field>().Last().Value);
            if(level==Disclosure.Masked)
            {
                Assert.Contains(vin[..11],json);
                Assert.Single(view.Data.Media!.Report.Events);
                Assert.StartsWith("62ABCD9F03",after[2]["uds"]!.ToString());
                Assert.EndsWith("EF",after[2]["uds"]!.ToString());
                Assert.Equal(technical.Length*2,view.Data.Fields[0].Raw.Length);
            }
            else
            {
                Assert.DoesNotContain(vin[..11],all);
                Assert.Empty(view.Data.Media!.Report.Events);
                Assert.Empty(view.Data.Fields[0].Raw);
                Assert.Equal(DateTime.UnixEpoch,view.Data.Header.Started);
            }
        }
        finally {root.Delete(true);}
    }
}
