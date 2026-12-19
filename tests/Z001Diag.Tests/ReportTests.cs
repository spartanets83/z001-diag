using Z001Diag.Core;
using Z001Diag.Reports;
using Z001Diag.Simulator;
using Z001Diag.Storage;
using PdfSharp.Pdf.IO;
using System.Text;

namespace Z001Diag.Tests;

public class ReportTests
{
    [Fact]
    public async Task E22Files()
    {
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            var folder=Environment.GetEnvironmentVariable("Z001_REPORTS")??temp.FullName;
            Directory.CreateDirectory(folder);
            var token=TestContext.Current.CancellationToken;
            var data=new Catalog();
            var model=data.Get("models","zeekr001-2024");
            model["by_module"]!["CEM"]=new System.Text.Json.Nodes.JsonObject {["DD01"]="004A38"};
            var car=new Vehicle(data,"zeekr001-2024",192);
            using var db=new Library(temp.FullName).Create("zeekr001-2024",true);
            db.Identify(car.Vin,"zeekr001-2024");
            var reader=new FaultReader(data,car,true);
            int id=db.BeginCheck(car.Vin,"zeekr001-2024");
            reader.Response=r=>db.SaveResponse(id,r.Address,r.Request,r.At,r.Raw,r.Nrc,r.Nack,r.Issue);
            int position=0;
            var scan=new Inspection(data,car,car.Vin,car.Gateway){
                Reader=reader,BeginCheck=(_,_)=>id,SaveModule=m=>db.Module(m.Address,m),
                SaveField=f=>{if(f.Raw.Length>0)db.Reading(1,++position,f.Address,f.Did,Convert.FromHexString(f.Raw),f);}
            };
            var passport=await scan.Run(true,token);
            db.Passport(passport);
            var check=scan.Check!;
            db.SaveCheck(id,check,check.State);
            var fault=check.Codes.First(c=>c.Sae=="P0AA6-1C");
            db.SaveDetails(id,fault.Address,fault.Code,await reader.Details(fault.Address,fault.Code,token));
            car.Charge=new(data,"estimated",192);
            var shot=await new BatteryReader(data,car).Capture(token,true);
            var series=await BatteryTests.ChargeSeries(data,"estimated");
            var start=DateTime.UtcNow;
            var charge=ChargeAnalysis.Calculate(data,series.Select(s=>s with {At=start+(s.At-DateTime.UnixEpoch)}).ToArray(),
                new(100,"kWh","full","profile"),shot,"NCM");
            db.SaveEnergy(new EnergyRecord(shot,Assessment.Evaluate(data,shot,"NCM",charge.Health),"NCM",
                passport.Odometer,charge.Reference,Guid.NewGuid(),charge,[],false));
            var now=DateTime.UtcNow;
            var entry=new MediaEntry("errors","logcat",now,"Demo <DHU> · audio service restarted",null);
            db.SaveMultimedia(new MediaData(new(now,[new("model","getprop",now,"DHU",null)],[entry],false),
                [new("SOC_DHU",0,"%",60,now,"EV_BATTERY_LEVEL / INFO_EV_BATTERY_CAPACITY × 100",null,null,null,false)]));
            db.Finish("complete");
            foreach(bool russian in new[]{true,false})
            foreach(var level in Enum.GetValues<Disclosure>())
            {
                var view=new SessionProjection(db,data,russian,level,MediaLogs.Confirmed);
                var report=new Report(view.Data,data,russian);
                string stem=Path.Combine(folder,$"Z001-{(russian?"ru":"en")}-{level}");
                var html=report.Html();
                File.WriteAllText(stem+".html",html);
                Assert.Contains(russian?"Паспорт автомобиля":"Vehicle details",html);
                Assert.Contains(russian?"800 В":"800 V",html);
                Assert.DoesNotContain(russian?"800 V":"800 В",html);
                Assert.Contains(russian?"12 В":"12 V",html);
                Assert.Contains("P0AA6-1C",html);
                Assert.Contains("SOC_DHU",html);
                Assert.Contains("#192",html);
                Assert.Contains(russian?"Расхождение":"Difference",html);
                Assert.DoesNotContain("<DHU>",html);
                if(level!=Disclosure.Anonymous)Assert.Contains("&lt;DHU&gt;",html);
                Assert.Contains(russian?"Номинал оценён":"Estimated rating",html);
                if(level==Disclosure.Full)Assert.Contains(car.Vin,html);
                else
                {
                    Assert.DoesNotContain(car.Vin,html);
                    Assert.DoesNotContain("SIM-VGM",html);
                    PrivacyTests.Clean(System.Net.WebUtility.HtmlDecode(html));
                }
                using var buffer=new MemoryStream();
                report.Pdf(buffer);
                File.WriteAllBytes(stem+".pdf",buffer.ToArray());
                buffer.Position=0;
                using var pdf=PdfReader.Open(buffer,PdfDocumentOpenMode.Import);
                Assert.True(pdf.PageCount>=3);
                Assert.Equal("Z001 Diag",pdf.Info.Author);
                Assert.Empty(pdf.Info.Subject);
                Assert.Empty(pdf.Info.Keywords);
                Assert.Equal(russian?"Диагностический отчёт":"Diagnostic report",pdf.Info.Title);
                if(level!=Disclosure.Full)
                {
                    var bytes=Encoding.Latin1.GetString(buffer.ToArray());
                    Assert.DoesNotContain(car.Vin,bytes);
                    Assert.DoesNotContain("SIM-VGM",bytes);
                }
            }
        }
        finally {temp.Delete(true);}
    }
}
