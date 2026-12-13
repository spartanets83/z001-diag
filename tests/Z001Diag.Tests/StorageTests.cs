using Z001Diag.Storage;
using System.IO.Compression;

namespace Z001Diag.Tests;

public class StorageTests
{
    [Fact]
    public void DurableCheckpointsAndIsolation()
    {
        var tmp = Directory.CreateTempSubdirectory();
        try
        {
            var lib = new Library(tmp.FullName);
            Guid id;
            using (var db = lib.Create("sea", true))
            {
                id = db.Id;
                db.Identify("XXX001AW0RS000001", "zeekr001-2024");
                db.Module("0x1001", "VGM");
                db.Reading(1, 1, "0x1001", "F190", [1], "first");
                db.Reading(1, 1, "0x1001", "F190", [2], "second");
                Assert.True(File.Exists(Path.Combine(lib.Folder(id), "records.sqlite-wal")));
                using var recovered = lib.Open(id);
                Assert.Equal("interrupted", recovered.Header().State);
                Assert.Equal("second", Assert.Single(recovered.Readings<string>()));
                Assert.Equal("VGM", Assert.Single(recovered.Modules<string>()));
                db.Passport("model");
                db.Finish("complete");
            }
            using (var saved = lib.Open(id)) Assert.Equal("model", saved.Passport<string>());
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(lib.Folder(Guid.NewGuid())).FullName,"records.sqlite"), "broken");
            List<Exception> warnings = [];
            Assert.True(Assert.Single(lib.List(warnings.Add)).Demo);
            Assert.Single(warnings);
            lib.Delete(id);
            Assert.False(Directory.Exists(lib.Folder(id)));
        }
        finally { tmp.Delete(true); }
    }

    [Fact]
    public void PortableAndPrivateLogs()
    {
        var tmp = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Equal(tmp.FullName, Locations.Resolve(tmp.FullName).Sessions);
            File.WriteAllText(Path.Combine(tmp.FullName, "portable.flag"), "");
            var paths = Locations.Resolve(application: tmp.FullName);
            Assert.True(paths.Portable);
            paths.Save(new List<int>{ 5 });
            Assert.Equal(5, Assert.Single(paths.Load<List<int>>(() => Assert.Fail())));
            File.WriteAllText(Path.Combine(tmp.FullName, "settings.json"), "{");
            bool warned = false;
            Assert.Empty(paths.Load<List<int>>(() => warned = true));
            Assert.True(warned);
            using var log = new AppLog(tmp.FullName, 100);
            for (int i = 0; i < 50; i++) log.Write(Event.Failed, new IOException("SIM-SECRET-123"), "XXX001AW0RS000001");
            string zip = Path.Combine(tmp.FullName, "bundle.zip");
            log.Bundle(zip);
            using var bundle = ZipFile.OpenRead(zip);
            Assert.Equal(10, bundle.Entries.Count);
            foreach (var entry in bundle.Entries)
            {
                using var input = new StreamReader(entry.Open());
                string text = input.ReadToEnd();
                Assert.DoesNotContain("SECRET", text);
                Assert.DoesNotContain("001AW", text);
                Assert.Contains("XXX*", text);
            }
        }
        finally { tmp.Delete(true); }
    }
}
