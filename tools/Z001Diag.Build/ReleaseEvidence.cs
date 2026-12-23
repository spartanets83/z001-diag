using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

internal static class ReleaseEvidence
{
    internal static void VerifyArchive(string path,string rid,string output)
    {
        using var zip=ZipFile.OpenRead(path);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in zip.Entries)
        {
            string relative=entry.FullName.Replace((char)92,'/');
            if(relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Any(part=>part is "." or "..") ||
                !names.Add(relative) || ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new InvalidDataException(relative);
        }
        foreach(string file in new[]{"App/portable.flag","docs/GUIDE.en.md","docs/GUIDE.ru.md",
            "README.md","ИНСТРУКЦИЯ.md","LICENSE","THIRD_PARTY.md","RELEASE_NOTES.md","Inter.txt"})
            if(zip.GetEntry(file)==null)throw new InvalidDataException(file);
        var version=XDocument.Load("Directory.Build.props").Descendants("Version").Single().Value;
        foreach(var project in new[]{"App","Simulator","Cli"})
        {
            using var input=zip.GetEntry($"{project}/Z001Diag.{project}.deps.json")!.Open();
            using var deps=System.Text.Json.JsonDocument.Parse(input);
            if(!deps.RootElement.GetProperty("libraries").TryGetProperty($"Z001Diag.{project}/{version}",out _))
                throw new InvalidDataException(project+" version");
        }
        List<string> elf=[];
        foreach(var entry in zip.Entries)
        {
            string name=entry.Name.ToLowerInvariant();
            if(name is "adb" or "adb.exe" || name.StartsWith("adb.",StringComparison.Ordinal) ||
                name.Contains("fakeadb",StringComparison.Ordinal) || name.StartsWith("z001diag.tests",StringComparison.Ordinal))
                throw new InvalidDataException(entry.FullName);
            if(rid!="linux-x64" || entry.Length<20)continue;
            using var input=entry.Open();
            var header=new byte[20];
            input.ReadExactly(header);
            if(header is not [127,69,76,70,..])continue;
            if(header[4]!=2 || header[5]!=1 || header[18]!=62 || header[19]!=0)throw new InvalidDataException(entry.FullName);
            elf.Add(entry.FullName);
        }
        if(rid!="linux-x64")return;
        foreach(var app in new[]{"App","Cli","Simulator"})
            if(!elf.Contains($"{app}/Z001Diag.{app}"))throw new InvalidDataException(app);
        File.WriteAllLines(Path.Combine(output,"elf-x64.txt"),elf);
    }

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
        foreach (string file in new[] { trx,coverage,Path.Combine(results,"audit.json"),Path.Combine(results,"E-21-argv.jsonl") })
            File.Copy(file,Path.Combine(folder,Path.GetFileName(file)),true);
        var tests = XDocument.Load(trx).Descendants().Where(n=>n.Name.LocalName=="UnitTestResult" &&
            (string?)n.Attribute("outcome")=="Passed").Select(n=>(string)n.Attribute("testName")!).Order().ToList();
        string[] groups = ["ArchitectureTests","GuardTests IlSafetyTests IsolationTests","CliTests ExchangeTests",
            "TraceTests TraceViolationTests","CatalogTests DataIntegrityTests","InspectionTests WindowTests",
            "InspectionTests PeriodicLateReplies","E08","E09","WindowTests ResourceTests","E11 BookTests DtcTests ScenarioTests","E12","E13Recording","E14E16Motion E14Physical","E15","E14E16Motion","E17","E18Capacity","E19","E20","E21 AdbTests WheelComparison",
            "E22Files E22Projection","IntegrityTests","E24 RoundTrip E11FullCheck",
            "E03Silent E25PowerLoss BatchTests LateProbeTests E13Recording","E26Guide E26PerUser",
            "ExchangeTests TransportAdvice RealServerDiscovery PeriodicLateReplies"];
        using var report = File.CreateText(Path.Combine(folder,"E-01-E-27.md"));
        report.WriteLine($"# Этап 6 · пройдено тестов {tests.Count}");
        for (int i=0;i<groups.Length;i++)
        {
            var names=groups[i].Split(' ');
            var matches=tests.Where(t=>names.Any(n=>t.Contains(n,StringComparison.Ordinal))).ToList();
            if (matches.Count==0) throw new InvalidDataException(groups[i]);
            report.WriteLine($"\n## Е-{i+1:00}\n");
            foreach(string test in matches) report.WriteLine("- "+test);
            if(i==24)report.WriteLine("\nПолные замеры см. в PERF-01.json, PERF-02, PERF-04.json, PERF-05.json и E-13-full.md.");
            if(i==25)report.WriteLine("\nУстановщик и проверки Windows — ожидает Windows.");
            if(i==26)report.WriteLine("\nУказаны проверки разработчика. Независимый симулятор Python — у Приёмщика.");
        }
    }
}
