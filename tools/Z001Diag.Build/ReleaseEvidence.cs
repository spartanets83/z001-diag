using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

internal static class ReleaseEvidence
{
    internal static void VerifyWindows(string path, string rid, string output)
    {
        using var archive = ZipFile.OpenRead(path);
        var expected = rid == "win-arm64" ? Machine.Arm64 : Machine.Amd64;
        var native = new SortedDictionary<string,List<string>>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(e => Path.GetExtension(e.Name) is ".dll" or ".exe"))
        {
            using var input = entry.Open();
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            buffer.Position = 0;
            using var pe = new PEReader(buffer);
            if (pe.HasMetadata) continue;
            var machine = pe.PEHeaders.CoffHeader.Machine;
            if (machine != expected) throw new InvalidDataException($"{entry.FullName}: {machine}");
            if (!native.TryGetValue(entry.Name, out var locations)) native.Add(entry.Name,locations=[]);
            locations.Add(entry.FullName.Split('/')[0]);
        }
        foreach (string required in new[] {"Z001Diag.App.exe","Z001Diag.Cli.exe","Z001Diag.Simulator.exe",
                     "e_sqlite3.dll","libSkiaSharp.dll","libHarfBuzzSharp.dll","av_libglesv2.dll"})
            if (!native.ContainsKey(required)) throw new InvalidDataException($"Missing {required}");
        string architecture = rid[4..];
        File.WriteAllLines(Path.Combine(output,$"pe-{architecture}.md"),
            new[] {"| PE | Machine | Каталоги |","|---|---|---|"}.Concat(native.Select(pair =>
                $"| {pair.Key} | 0x{(int)expected:X4} {architecture.ToUpperInvariant()} | {string.Join(", ",pair.Value.Order())} |")));
    }

    internal static void Tests(string folder,string results)
    {
        string trx = Path.Combine(results,"tests.trx");
        string coverage = Directory.EnumerateFiles(results,"coverage.cobertura.xml",SearchOption.AllDirectories)
            .First(f=>Guid.TryParse(Path.GetFileName(Path.GetDirectoryName(f)),out _));
        foreach (string file in new[] { trx,coverage,Path.Combine(results,"audit.json") })
            File.Copy(file,Path.Combine(folder,Path.GetFileName(file)),true);
        var tests = XDocument.Load(trx).Descendants().Where(n=>n.Name.LocalName=="UnitTestResult" &&
            (string?)n.Attribute("outcome")=="Passed").Select(n=>(string)n.Attribute("testName")!).Order().ToList();
        string[] groups = ["ArchitectureTests","GuardTests IlSafetyTests IsolationTests","CliTests ExchangeTests",
            "TraceTests TraceViolationTests","CatalogTests DataIntegrityTests","InspectionTests WindowTests",
            "InspectionTests PeriodicLateReplies","E08","E09","WindowTests ResourceTests","E11 BookTests DtcTests ScenarioTests","E12","E13Recording","E14E16Motion E14Physical","E15","E14E16Motion","E17","E18Capacity","E19","E20"];
        using var report = File.CreateText(Path.Combine(folder,"E-01-E-20.md"));
        report.WriteLine($"# Этап 4 · пройдено тестов {tests.Count}");
        for (int i=0;i<groups.Length;i++)
        {
            var names=groups[i].Split(' ');
            var matches=tests.Where(t=>names.Any(n=>t.Contains(n,StringComparison.Ordinal))).ToList();
            if (matches.Count==0) throw new InvalidDataException(groups[i]);
            report.WriteLine($"\n## Е-{i+1:00}\n");
            foreach(string test in matches) report.WriteLine("- "+test);
        }
    }
}
