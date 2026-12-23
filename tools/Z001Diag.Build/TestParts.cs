using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

// The complete suite in one process took twelve minutes, because window tests share one interface thread.
// Every part is a separate process with its own copy of the test output (coverlet rewrites the assemblies in place).
// The last part of the first phase is "everything else", so a new test class can never be left out.
internal static class TestParts
{
    private static readonly string[][] Together =
    [
        ["CarReplayTests"], ["PurchaseTests"], ["ClearingTests"], ["LiveTests", "ResearchTests"], ["StageTwoWindow", "WindowTests"], ["BatteryTests", "StageOneTests"]
    ];
    // The port table and the five-second discovery limit are measured without anything running next to them.
    private static readonly string[] Alone = ["CliTests", "TestPorts"];
    private const string Skipped = "FullyQualifiedName!~E18Realtime";

    internal static void Run(string results)
    {
        string work = Path.GetFullPath("local/test-parts");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        string source = Path.GetFullPath("tests/Z001Diag.Tests/bin/Debug/net10.0");
        static string Class(string name) => $"FullyQualifiedName~Z001Diag.Tests.{name}.";
        var filters = Together.Select(names => $"({string.Join('|', names.Select(Class))})&{Skipped}")
            .Append(string.Join('&', Together.SelectMany(n => n).Concat(Alone).Select(n => Class(n).Replace("~", "!~", StringComparison.Ordinal)).Append(Skipped))).ToList();
        try
        {
            var tasks = filters.Select((filter, i) => Task.Run(() => Start(source, work, results, i + 1, filter))).ToArray();
            int[] codes = Task.WhenAll(tasks).GetAwaiter().GetResult();
            int last = Start(source, work, results, filters.Count + 1, string.Join('|', Alone.Select(Class)));
            if (codes.Append(last).Any(code => code != 0)) throw new InvalidOperationException("Tests failed. See the parts in " + results);
        }
        finally { if (Directory.Exists(work)) Directory.Delete(work, true); }
        var parts = Directory.GetDirectories(results, "part-*").Order(StringComparer.Ordinal).ToArray();
        MergeResults(parts.Select(p => Path.Combine(p, "tests.trx")).ToArray(), Path.Combine(results, "tests.trx"));
        MergeCoverage(parts.Select(p => Directory.GetFiles(p, "coverage.cobertura.xml", SearchOption.AllDirectories)
            .First(f => Guid.TryParse(Path.GetFileName(Path.GetDirectoryName(f)), out _))).ToArray(), results);
    }

    private static int Start(string source, string work, string results, int number, string filter)
    {
        // Tests find the repository above themselves and the configuration in the name of the parent folder.
        string copy = Path.Combine(work, number.ToString(CultureInfo.InvariantCulture), "Debug", "net10.0");
        Copy(source, copy);
        string output = Directory.CreateDirectory(Path.Combine(results, "part-" + number)).FullName;
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "test", Path.Combine(copy, "Z001Diag.Tests.dll"), "--filter", filter, "--collect", "XPlat Code Coverage",
            "--test-adapter-path", copy, "--test-adapter-path", Collector(), "--results-directory", output, "--logger", "trx;LogFileName=tests.trx" })
            info.ArgumentList.Add(argument);
        var timer = Stopwatch.StartNew();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Cannot invoke dotnet.");
        var errors = process.StandardError.ReadToEndAsync();
        string text = process.StandardOutput.ReadToEnd() + errors.GetAwaiter().GetResult();
        process.WaitForExit();
        lock (Together) Console.WriteLine($"--- part {number}: exit {process.ExitCode}, {timer.Elapsed.TotalSeconds:F0} s{Environment.NewLine}{text.TrimEnd()}");
        return process.ExitCode;
    }

    private static string Collector()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes("tests/Z001Diag.Tests/packages.lock.json"));
        string version = json.RootElement.GetProperty("dependencies").EnumerateObject().First().Value.GetProperty("coverlet.collector").GetProperty("resolved").GetString()!;
        string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return Path.GetDirectoryName(Directory.GetFiles(Path.Combine(packages, "coverlet.collector", version, "build"), "coverlet.collector.dll", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Last())!;
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string folder in Directory.GetDirectories(from))
        {
            string target = Path.Combine(to, Path.GetFileName(folder));
            // Native libraries of all platforms: 600 MB that nobody changes.
            if (Path.GetFileName(folder) == "runtimes" && !OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(target, folder);
            else Copy(folder, target);
        }
    }

    private static void MergeResults(string[] files, string target)
    {
        var all = files.Select(f => XDocument.Load(f)).ToArray();
        var ns = all[0].Root!.Name.Namespace;
        foreach (var section in new[] { "Results", "TestDefinitions", "TestEntries" })
            all[0].Root!.Element(ns + section)!.Add(all.Skip(1).SelectMany(d => d.Root!.Element(ns + section)!.Elements()));
        var counters = all[0].Descendants(ns + "Counters").Single();
        foreach (var attribute in counters.Attributes())
            attribute.Value = all.Sum(d => ReferenceEquals(d, all[0]) ? int.Parse(attribute.Value, CultureInfo.InvariantCulture) :
                (int)d.Descendants(ns + "Counters").Single().Attribute(attribute.Name)!).ToString(CultureInfo.InvariantCulture);
        var names = all[0].Descendants(ns + "UnitTestResult").Select(r => (string)r.Attribute("testName")!).ToArray();
        if (names.Length != names.Distinct().Count()) throw new InvalidOperationException("A test ran in two parts.");
        all[0].Save(target);
        Console.WriteLine($"Tests: {names.Length}, passed {(string)counters.Attribute("passed")!}, failed {(string)counters.Attribute("failed")!}");
    }

    private static void MergeCoverage(string[] files, string results)
    {
        static IEnumerable<(string Key, XElement Line)> Lines(XDocument report) =>
            from package in report.Descendants("package")
            from type in package.Descendants("class")
            from line in type.Descendants("line")
            let method = line.Ancestors("method").FirstOrDefault()
            select (string.Join('|', (string)package.Attribute("name")!, (string)type.Attribute("name")!, (string)type.Attribute("filename")!,
                (string?)method?.Attribute("name"), (string?)method?.Attribute("signature"), (string)line.Attribute("number")!), line);
        var hits = new Dictionary<string, long>(StringComparer.Ordinal);
        var all = files.Select(f => XDocument.Load(f)).ToArray();
        foreach (var report in all)
            foreach (var group in Lines(report).GroupBy(x => x.Key))
                hits[group.Key] = hits.GetValueOrDefault(group.Key) + group.Max(x => (long)x.Line.Attribute("hits")!);
        var merged = all[0];
        // Only lines are merged; branch figures of one part would be wrong for the whole suite.
        foreach (var attribute in merged.Descendants().Attributes().Where(a => a.Name.LocalName is "branch-rate" or "branches-covered" or "branches-valid" or "condition-coverage").ToArray()) attribute.Remove();
        merged.Descendants("conditions").Remove();
        int known = 0;
        foreach (var (key, line) in Lines(merged))
        {
            line.SetAttributeValue("hits", hits[key]);
            known++;
        }
        if (known == 0 || all.Any(r => Lines(r).Count() != known)) throw new InvalidOperationException("The parts measured different assemblies.");
        static void Rate(XElement element, IEnumerable<XElement> lines)
        {
            var list = lines.ToArray();
            if (list.Length > 0) element.SetAttributeValue("line-rate", Math.Round((decimal)list.Count(l => (long)l.Attribute("hits")! > 0) / list.Length, 4).ToString(CultureInfo.InvariantCulture));
        }
        static IEnumerable<XElement> Own(XElement type) => type.Element("lines")!.Elements("line");
        foreach (var method in merged.Descendants("method")) Rate(method, method.Descendants("line"));
        foreach (var type in merged.Descendants("class")) Rate(type, Own(type));
        foreach (var package in merged.Descendants("package")) Rate(package, package.Descendants("class").SelectMany(Own));
        var every = merged.Descendants("class").SelectMany(Own).ToArray();
        Rate(merged.Root!, every);
        merged.Root!.SetAttributeValue("lines-covered", every.Count(l => (long)l.Attribute("hits")! > 0));
        merged.Root!.SetAttributeValue("lines-valid", every.Length);
        string folder = Directory.CreateDirectory(Path.Combine(results, Guid.NewGuid().ToString())).FullName;
        merged.Save(Path.Combine(folder, "coverage.cobertura.xml"));
    }
}
