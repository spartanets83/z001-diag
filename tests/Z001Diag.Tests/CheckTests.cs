using Z001Diag.Core;
using Z001Diag.Storage;
using Microsoft.Data.Sqlite;

namespace Z001Diag.Tests;

public class CheckTests
{
    [Fact]
    public void E12ComparisonAndRecovery()
    {
        const string vin="XXX001AW0RS000001";
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var lib=new Library(root.FullName);
            using var db=lib.Create("sea",true);
            db.Identify(vin,"sea");
            var module=new CheckedModule("0x1001","VGM","gateway","ok",255,255,255);
            var code=new Fault(module.Address,module.Module,"0AA61C",9,255,null,null,["active","confirmed"]);
            FaultCheck Check(string other)
            {
                int id=db.BeginCheck(vin,"sea");
                var check=new FaultCheck(id,vin,"sea",DateTime.UtcNow);
                check.Modules.Add(module);
                check.Codes.AddRange([code,code with { Code=other }]);
                db.SaveResponse(id,module.Address,"190A",DateTime.UtcNow,[127,25,18],18,null,"nrc");
                db.SaveCheck(id,check,"active",module.Address,module,check.Codes.Select(c=>(c.Code,(object)c)));
                using var second=lib.Open(db.Id);
                Assert.Equal("active",second.Checks<FaultCheck>()[0].State);
                check.State="complete";
                db.SaveCheck(id,check,check.State);
                return check;
            }
            var a=Check("C10187");
            var b=Check("C10287");
            db.SaveDetails(b.Id,module.Address,code.Code,new FaultDetails(module.Address,code.Code,[],[],5,[]));
            var checks=db.Checks<FaultCheck>();
            Assert.Equal(2,checks.Count);
            Assert.Equal<byte?>(5,Assert.Single(db.Details<FaultDetails>(b.Id)).Detection);
            Assert.Empty(db.Details<FaultDetails>(a.Id));
            var diff=FaultCheck.Compare(checks[1],checks[0]);
            Assert.Equal("C10287",Assert.Single(diff.Appeared).Code);
            Assert.Equal("C10187",Assert.Single(diff.Disappeared).Code);
            var same=Assert.Single(diff.Remaining);
            Assert.Equal(8,same.Bits.Length);
            Assert.True(same.Bits[0]);
            Assert.Equal("P0AA6-1C",same.Sae);
            Assert.False(same.Permanent);
            Assert.Equal(2,b.Count("active"));
            Assert.Equal((a.At,2),FaultCheck.History(checks,vin,same));
            b.State="partial";
            b.Modules.Add(module with { Address="0x1B61", State="invalid" });
            var partial=FaultCheck.Compare(a,b);
            Assert.Empty(partial.Uncertain);
            Assert.Equal("C10287",Assert.Single(partial.Appeared).Code);
            Assert.Equal("C10187",Assert.Single(partial.Disappeared).Code);
            b.Modules[0]=module with { SupportedMask=1 };
            Assert.Equal(2,FaultCheck.Compare(a,b).Uncertain.Count);
            b.Modules[0]=module with { State="invalid" };
            Assert.Equal(2,FaultCheck.Compare(a,b).Uncertain.Count);
            Assert.Throws<ArgumentException>(()=>FaultCheck.Compare(a,b with { Vin="" }));
            db.Dispose();
            using var sqlite=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=Path.Combine(lib.Folder(db.Id),"records.sqlite"),Pooling=false}.ToString());
            sqlite.Open();
            using var command=sqlite.CreateCommand();
            command.CommandText="DROP TABLE dtc_details; DROP TABLE dtc_responses; DROP TABLE dtc_support; DROP TABLE dtc_codes; DROP TABLE checked_modules; DROP TABLE checks; PRAGMA user_version=1;";
            command.ExecuteNonQuery();
            using(var old=lib.Open(db.Id)) Assert.Empty(old.Checks<FaultCheck>());
            command.CommandText="PRAGMA user_version=99";
            command.ExecuteNonQuery();
            Assert.Throws<InvalidDataException>(()=>lib.Open(db.Id));
        }
        finally {root.Delete(true);}
    }
}
