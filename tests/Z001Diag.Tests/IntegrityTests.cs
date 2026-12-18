using Z001Diag.Core;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class IntegrityTests
{
    [Theory]
    [InlineData(0,0,false)]
    [InlineData(1000,1050,false)]
    [InlineData(9900,10000,false)]
    [InlineData(19900,20000,false)]
    [InlineData(9899,10000,true)]
    public void E23Mileage(int left,int right,bool warning)
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            var data=new Catalog();
            using var db=new Library(folder.FullName).Create("sea",true);
            const string vin="XXX001AW0RS000001";
            db.Identify(vin,"sea");
            var at=DateTime.UtcNow;
            void Save(string address,int km,string unit="km",bool missing=false)
            {
                var field=new Field(address,"DD01",km.ToString("X6"),km.ToString(),at,"experimental",unit,Missing:missing);
                db.Reading(1,1,address,field.Did,Convert.FromHexString(field.Raw),field);
            }
            Save("0x1001",left);
            Save("0x1011",99000,"mi");
            Save("0x1012",99000,missing:true);
            db.Module("0x1011",new Module("other","0x1011","unknown",true,false,true));
            db.Module("0x1012",new Module("silent","0x1012","no-response",false,false));
            var srs=data.Get("modules","SRS")["address"]!.ToString();
            var raw=new Field(srs,"F189","FF00","FF00",at,"experimental");
            db.Reading(1,2,srs,raw.Did,[255,0],raw);
            foreach(var pair in new[]{(vin,"sea"),("XXX001AW0RS000002","sea"),(vin,"alternate")})
            {
                int id=db.BeginCheck(pair.Item1,pair.Item2);
                var check=new FaultCheck(id,pair.Item1,pair.Item2,at);
                check.Codes.Add(new(srs,"SRS","C10087",1,255,null,null,[]));
                db.SaveCheck(id,check,"complete");
                db.SaveDetails(id,srs,"C10087",new FaultDetails(srs,"C10087",
                    [new(2,"DD01",right.ToString("X6"),Unit:"km"),new(3,"DD01","FFFFFF",true,Unit:"km")],[],null,[]));
                db.SaveResponse(id,srs,"1904C10087FF",at,[0x59,4,1],null,null,null);
                db.SaveResponse(id,srs,"22EE13",at,[0x62],null,null,null);
            }
            var result=Integrity.Read(db,data,true);
            Assert.Equal(2,result.Sources.Count);
            var snapshot=Assert.Single(result.Sources,s=>s.Code=="C10087");
            Assert.Equal((byte)2,snapshot.Record);
            Assert.Equal(right,snapshot.Km);
            Assert.Null(snapshot.SnapshotAge(at));
            Assert.Equal(warning?1:0,result.Gaps.Count);
            if(warning)Assert.Equal(1.01m,result.Gaps[0].Percent);
            Assert.Equal(new[]{"foreign","no-response","profile","unknown","vin"},result.Issues.Select(i=>i.Reason).Order());
            Assert.True(Assert.Single(result.Srs.Fields).RawOnly);
            Assert.Equal("C10087",Assert.Single(result.Srs.Codes).Fault.Code);
            Assert.Equal("1904C10087FF",Assert.Single(result.Srs.Responses).Request);
        }
        finally {folder.Delete(true);}
    }
}
