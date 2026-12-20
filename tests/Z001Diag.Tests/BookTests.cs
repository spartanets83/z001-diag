using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class BookTests
{
    [Theory]
    [InlineData("P1000 P3300 P3A00 B1000 B2000 C1000 C2000 U1000 U2000", true)]
    [InlineData("P0000 P2000 P3400 P3900 B3000 C3000 U3000", false)]
    public void NotesAcrossModules(string codes, bool specific)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new Locations(root.FullName, "", true);
            foreach (var sae in codes.Split(' '))
            {
                string hex = DtcBook.Hex(sae + "-00");
                var a = new Fault("0x1001", "A", hex, 0, 0, null, null, []);
                var b = a with { Address = "0x1002" };
                var notes = new DtcNotes(paths);
                notes.Save(hex, "legacy");
                notes.Save(hex, "A", a.NoteAddress);
                Assert.Equal(specific ? null : "A", notes.Get(hex, address:b.NoteAddress));
                notes.Save(hex, "B", b.NoteAddress);
                var reopened = new DtcNotes(paths);
                Assert.Equal(specific ? "A" : "B", reopened.Get(hex, address:a.NoteAddress));
                Assert.Equal(specific ? "legacy" : "B", reopened.Get(hex));
                Assert.Throws<ArgumentException>(() => notes.Save(hex, "bad", "../bad"));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CheckedMeaningsForTheZeekr()
    {
        // Stage 7, trip 3: meanings above 90 % confidence, the failure type for every code, the module filter.
        var book=new DtcBook(new Catalog());
        var config=book.Describe(DtcBook.Hex("U2300-55"),true,"TCAM2_5G");
        Assert.Equal("verified",config.Confidence);
        Assert.Equal("volvo-tj-u2300",config.Source);
        Assert.Contains("конфигурац",config.Text,StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Не сконфигурирован",config.Failure);
        Assert.NotNull(config.Note);
        var parking=book.Describe(DtcBook.Hex("B1B36-92"),true,"WAM");
        Assert.Contains("датчик парковки",parking.Text);
        Assert.Equal("Неверная работа или характеристики",parking.Failure);
        Assert.StartsWith(parking.Text+" — ",parking.Meaning);
        Assert.Equal("Parking aid ultrasonic sensor (side sensor, position not published)",book.Describe(DtcBook.Hex("B129C-92"),false,"WAM").Text);
        foreach(string? module in new[]{null,"ADCU"})
        {
            var other=book.Describe(DtcBook.Hex("B1B36-92"),false,module);
            Assert.Equal("Body: manufacturer code, no public definition",other.Text);
            Assert.Null(other.Note);
        }
        var maker=book.Describe(DtcBook.Hex("U1107-83"),true,"ADCU");
        Assert.Contains("код производителя",maker.Text);
        Assert.Equal("Неверная защитная сумма сигнала",maker.Failure);
        var charger=book.Describe(DtcBook.Hex("P0D27-01"),true,"VDDM");
        Assert.Equal("verified",charger.Confidence);
        Assert.Equal("Бортовое зарядное устройство: слишком низкое входное напряжение",charger.Text);
        Assert.NotNull(charger.Note);
        Assert.Equal("verified",book.Describe(DtcBook.Hex("U0121-87"),false).Confidence);
        Assert.Equal("Missing message",book.Describe(DtcBook.Hex("U0121-87"),false).Failure);
        Assert.False(DtcBook.Maker("P0D27"));
        Assert.False(DtcBook.Maker("P2D27"));
        Assert.True(DtcBook.Maker("P1D27"));
        Assert.True(DtcBook.Maker("P3300"));
        Assert.False(DtcBook.Maker("P3400"));
        Assert.True(DtcBook.Maker("C2006"));
        Assert.False(DtcBook.Maker("U3003"));
        var rows=new Catalog().Rows("zeekr").ToList();
        Assert.True(rows.Count>=90);
        Assert.All(rows,r=>Assert.Equal("verified",(string?)r["status"]));
        Assert.All(new Catalog().Rows("ftb"),r=>Assert.Equal("sae-j2012",(string?)r["reference"]));
        Assert.Equal("Без уточнения",book.Describe(DtcBook.Hex("B12BD-00"),true,"ADCU").Failure);
        Assert.Equal("Неисправность компонента",book.Describe(DtcBook.Hex("C055F-9A"),true,"BBM").Failure);
    }

    [Fact]
    public void CodeDescriptionAndNotes()
    {
        for(int i=0;i<65536;i++)
        {
            var hex=$"{i:X4}FF";
            Assert.Equal(hex,DtcBook.Hex(DtcBook.Sae(hex)));
        }
        Assert.Equal("P0AA6-1C",DtcBook.Sae("0AA61C"));
        Assert.Throws<FormatException>(()=>DtcBook.Hex("B4444-AA"));
        Assert.Throws<FormatException>(()=>DtcBook.Sae("XY"));
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var dtc=root.CreateSubdirectory("dtc");
            File.WriteAllText(Path.Combine(dtc.FullName,"zeekr.yaml"),
                """[{"id":"P0AA6-1C","code":"P0AA6-1C","ru":"Тест","en":"Test","status":"experimental","source":"project"}]""");
            var book=new DtcBook(new(root.FullName));
            Assert.Equal("Тест",book.Describe("0AA61C",true).Text);
            Assert.Equal("obdex",book.Describe("0AA600",true).Source);
            Assert.Contains("изоляции",book.Describe("0AA600",true).Text);
            Assert.Contains("Isolation",book.Describe("0AA600",false).Text);
            Assert.Equal("Chassis",book.Describe("7FFFFF",false).Text);
            Assert.Equal("Missing message",book.Describe("C10187",false).Failure);
            var view=book.Domains([new("VGM","0x1001","responded",true,true),new("test","0x1010","no-response",false,false)],
                [("0x1001","C10187")]);
            Assert.Contains("U0101-87",Assert.Single(view[0].Lost));
            Assert.Equal("test",Assert.Single(view[1].Silent));
            var notes=new DtcNotes(new(root.FullName,"",true));
            Assert.Null(notes.Get("C10187"));
            notes.Save("C10187","my note");
            Assert.Equal("my note",notes.Get("C10187"));
            Assert.Throws<ArgumentException>(()=>notes.Save("../bad",""));
            bool invalid=false;
            File.WriteAllText(Directory.GetFiles(root.FullName,"*.json",SearchOption.AllDirectories).Single(),"{");
            Assert.Null(notes.Get("C10187",()=>invalid=true));
            Assert.True(invalid);
        }
        finally { root.Delete(true); }
    }
}
