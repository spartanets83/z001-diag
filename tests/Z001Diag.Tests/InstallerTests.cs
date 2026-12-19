using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class InstallerTests
{
    [Fact]
    public void E26PerUser()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(!File.Exists(Path.Combine(root.FullName,"Z001Diag.slnx")))root=root.Parent!;
        var script=File.ReadAllText(Path.Combine(root.FullName,"installer","setup.iss"));
        foreach(var key in new[]{"PrivilegesRequired=lowest",@"{localappdata}\Programs\Z001Diag",
            "portable.flag","MB_DEFBUTTON2","UninstallSilent","SessionName(Item.Name)","PlainDir(Path)",
            "win-arm64","x64compatible","{userprograms}","records.sqlite","trace.jsonl","z001.session"})
            Assert.Contains(key,script);
        foreach(var key in new[]{"DelTree","[Run]","[UninstallRun]","netsh","firewall","{common","HKLM"})
            Assert.DoesNotContain(key,script,StringComparison.OrdinalIgnoreCase);
        var ps=File.ReadAllText(Path.Combine(root.FullName,"build.ps1"));
        foreach(var key in new[]{"installer","ISCC.exe","win-x64","win-arm64","SHA256SUMS","Get-FileHash"})
            Assert.Contains(key,ps);
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName,"portable.flag"),"");
            var paths=Locations.Resolve(application:folder.FullName);
            Assert.True(paths.Portable);
            var library=new Library(paths.Sessions);
            Guid id;
            using(var session=library.Create("sea",true))id=session.Id;
            Assert.Equal(id.ToString("N"),File.ReadAllText(Path.Combine(library.Folder(id),"z001.session")));
            library.Delete(id);
            Assert.False(Directory.Exists(library.Folder(id)));
            paths.Save(new[]{"en","dark"});
            Assert.Equal(new[]{"en","dark"},paths.Load<List<string>>(()=>Assert.Fail()));
            Assert.Equal(Path.Combine(folder.FullName,"sessions"),paths.Sessions);
        }
        finally {folder.Delete(true);}
    }
}
