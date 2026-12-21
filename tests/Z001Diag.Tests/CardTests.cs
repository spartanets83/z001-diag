using Z001Diag.Core;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

// rc.9: the diagnostic card, the age of a code from its snapshot, who complains about whom, the change between two checks,
// the copy of state and the search for a value from the car's screen.
public sealed class CardTests
{
    private static readonly Catalog Data=new();
    private static readonly DtcDecoder Decoder=new(Data,false);

    private static Fault Code(string address,string module,string sae,byte status)=>
        new(address,module,DtcBook.Hex(sae),status,0xFF,null,null,Decoder.Categories(status,0xFF,false));

    private sealed class Car : IDiagChannel
    {
        public List<string> Requests { get; }=[];
        public Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target,ReadRequest request,CancellationToken token)
        {
            string uds=Convert.ToHexString(request.Uds);
            Requests.Add($"{target:X4}:{uds}");
            string answer=uds switch
            {
                "1903"=>"5903"+"D11200"+"01",                                  // U1112-00 has snapshot record 01
                "1914"=>"5914"+"D11200"+"05",                                  // fault detection counter 5
                "22DD00"=>"62DD00"+"00100000",                                 // clock now: 0x100000 x 0.1 s
                "22DD01"=>"62DD01"+"004CAC",                                   // odometer now: 19 628 km
                _ when uds.StartsWith("1904D1120001",StringComparison.Ordinal)=>
                    "5904D112002F"+"01"+"03"+"DD01"+"004C00"+"DD00"+"000F2B00"+"DD02"+"32",
                _=>"7F1931"
            };
            return Task.FromResult<IReadOnlyList<DiagReply>>([new(target,Convert.FromHexString(answer))]);
        }
    }

    [Fact]
    public async Task SnapshotsGiveTheAgeOfEveryRealCode()
    {
        var car=new Car();
        var reader=new FaultReader(Data,car);
        var check=new FaultCheck(1,"XXX001AW0RS000001","zeekr001-2024",DateTime.UtcNow);
        check.Codes.Add(Code("0x1301","ADCU","U1112-00",0x2F));
        check.Codes.Add(Code("0x1301","ADCU","U1113-00",0x50));        // only "not tested": no snapshot is read for it
        List<FaultDetails> saved=[];
        await reader.Snapshots(check,saved.Add,TestContext.Current.CancellationToken);
        var detail=Assert.Single(saved);
        Assert.Same(detail,Assert.Single(check.Details));
        Assert.Equal(1,car.Requests.Count(r=>r.EndsWith(":1903",StringComparison.Ordinal)));
        Assert.DoesNotContain(car.Requests,r=>r.Contains("D11300",StringComparison.Ordinal));
        Assert.All(car.Requests,r=>Assert.Matches("^1301:(19|22DD0)",r));
        var age=FaultAge.Of(Data,detail)!;
        Assert.Equal(19456m,age.LastKm);
        Assert.Equal(172m,age.KmAgo);
        Assert.Equal((0x100000-0x0F2B00)*0.1/86400,age.DaysAgo!.Value,6);
        Assert.Equal((byte)5,age.Detection);
        Assert.Equal(12.5m,age.Volts);
        // TCAM keeps its odometer little-endian.
        var tcam=new FaultDetails("0x1011",DtcBook.Hex("U2300-55"),[new(1,"DD01","AC4C00")],[],null,[]) { OdometerNow="AD4C00" };
        Assert.Equal(19628m,FaultAge.Of(Data,tcam)!.LastKm);
        Assert.Equal(1m,FaultAge.Of(Data,tcam)!.KmAgo);
        Assert.Null(FaultAge.Of(Data,null));
    }

    [Fact]
    public void TheCardSortsCodesInThreeLevels()
    {
        var book=new DtcBook(Data);
        TriageItem Of(Fault f)=>Triage.Of(Data,book,f,true,"zeekr001-2024");
        var adcu=Of(Code("0x1301","ADCU","U1107-83",0x2F));
        Assert.Equal((Urgency.Plan,"triageActive","hintBus"),(adcu.Level,adcu.Reason,adcu.Hint));
        var quiescent=Of(Code("0x1A01","CEM","U1022-68",0x6D));
        Assert.Equal((Urgency.Watch,"triageEvent"),(quiescent.Level,quiescent.Reason));
        Assert.Null(quiescent.Hint);
        Assert.Contains("12 В",quiescent.Meaning.Note);
        Assert.Equal(Urgency.Stop,Of(Code("0x1701","BBM","C0020-01",0x2F)).Level);
        Assert.Equal("triageLamp",Of(Code("0x1A01","CEM","B1000-00",0xAF)).Reason);
        var parking=Of(Code("0x1015","WAM","B1B36-92",0x28));
        Assert.Equal((Urgency.Watch,"triageStored"),(parking.Level,parking.Reason));
        Assert.Equal(Urgency.Plan,Of(Code("0x1670","PSCM1670","U144E-87",0x28)).Level);
        var config=Of(Code("0x1011","TCAM2_5G","U2300-55",0x60));
        Assert.Equal((Urgency.Watch,"triageHistory",true),(config.Level,config.Reason,config.Calibration));
        var calibration=Of(Code("0x1344","FLR3","U1107-54",0x28));
        Assert.Equal((Urgency.Plan,"triageCalibration","hintSetup"),(calibration.Level,calibration.Reason,calibration.Hint));
        var check=new FaultCheck(1,"XXX001AW0RS000001","zeekr001-2024",DateTime.UtcNow);
        check.Codes.AddRange([Code("0x1015","WAM","B1B36-92",0x28),Code("0x1701","BBM","C0020-01",0x2F),
            Code("0x1301","ADCU","U1107-83",0x2F),Code("0x1301","ADCU","U1113-00",0x50)]);
        Assert.Equal([Urgency.Stop,Urgency.Plan,Urgency.Watch],Triage.Card(Data,check,false).Select(t=>t.Level));
    }

    [Fact]
    public void ComplaintsNameTheLostModule()
    {
        var check=new FaultCheck(1,"XXX001AW0RS000001","zeekr001-2024",DateTime.UtcNow);
        check.Codes.AddRange([Code("0x1301","ADCU","U112A-00",0x2F),Code("0x1601","VDDM","U0140-87",0x28),
            Code("0x1001","VGM","U1147-00",0x20),Code("0x1015","WAM","B1B36-92",0x28)]);
        Module[] modules=[new("ADCU","0x1301","responded",true,false),new("DHU1201","0x1201","responded",true,false),
            new("CEM","0x1A01","responded",true,false),new("TCAM2_5G","0x1011","no-response",false,false)];
        var list=Topology.Of(Data,check,modules);
        Assert.Equal(3,list.Count);
        var ihu=list.Single(c=>c.Fault.Module=="ADCU");
        Assert.Equal(("DHU1201","0x1201",(bool?)true),(ihu.TargetModule,ihu.TargetAddress,ihu.TargetResponded));
        Assert.Equal("CEM",list.Single(c=>c.Fault.Module=="VDDM").TargetModule);
        var tcam=list.Single(c=>c.Fault.Module=="VGM");
        Assert.Equal(("TCAM2_5G",(bool?)false),(tcam.TargetModule,tcam.TargetResponded));
    }

    [Fact]
    public void TheCompareShowsAChangedStatus()
    {
        var before=new FaultCheck(1,"XXX001AW0RS000001","zeekr001-2024",DateTime.UtcNow);
        var after=new FaultCheck(2,before.Vin,before.Profile,DateTime.UtcNow);
        foreach (var c in new[]{before,after})
            c.Modules.Add(new("0x1301","ADCU","adas","ok",0xFF,0xFF));
        before.Codes.Add(Code("0x1301","ADCU","U112A-00",0x2F));
        after.Codes.Add(Code("0x1301","ADCU","U112A-00",0x28));
        var diff=FaultCheck.Compare(before,after);
        var (was,now)=Assert.Single(diff.Changed);
        Assert.Equal(((byte)0x2F,(byte)0x28),(was.Status,now.Status));
        Assert.Single(diff.Remaining);
    }

    [Fact]
    public void TheCopyOfStateKeepsSoftwareOnly()
    {
        Field F(string address,string did,string value)=>new(address,did,"01",value,DateTime.UtcNow,"verified");
        var rows=SoftwareState.Rows(Data,[new("VGM","0x1001","responded",true,false)],
            [F("0x1001","F188","8893041 C"),F("0x1001","F190","XXX001AW0RS000001"),F("0x1001","D0D0","ZEEKR_6.0;1"),F("0x1201","F195","A1")]);
        Assert.Equal(["D0D0","F188","F195"],rows.Select(r=>r.Did));
        Assert.Equal("VGM",rows[0].Module);
        Assert.Equal("0x1201",rows[2].Module);
        var csv=SoftwareState.Csv(rows);
        Assert.StartsWith("address;module;did;value\n",csv,StringComparison.Ordinal);
        Assert.Contains("\"ZEEKR_6.0;1\"",csv,StringComparison.Ordinal);
        Assert.DoesNotContain("XXX001",csv,StringComparison.Ordinal);
    }

    [Fact]
    public void AValueFromTheScreenIsFoundInFourPlaces()
    {
        var at=DateTime.UtcNow;
        Probe[] probes=[new(0x1601,0xD282,"responded","62D282"+"00E600E700E600E6",at),
            new(0x1601,0xD283,"responded","62D283"+"17",at),
            new(0x1A01,0x4000,"no-response","",at),
            new(0x1A01,0x402A,"responded","62402A"+"7C",at)];
        var tyres=ValueSearch.Find(probes,"pressure",2.3m);
        Assert.Equal((0xD282,4),(tyres[0].Did,tyres[0].Places));
        Assert.Equal(0.01m,tyres[0].Factor);
        Assert.Contains(tyres,m=>m.Did==0xD283);
        var volts=ValueSearch.Find(probes,"voltage",12.4m);
        Assert.Equal((ushort)0x402A,Assert.Single(volts,m=>m.Factor==0.1m).Did);
        Assert.Empty(ValueSearch.Find(probes,"percent",77m));
    }
}
