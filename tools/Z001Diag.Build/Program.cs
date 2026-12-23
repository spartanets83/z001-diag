using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

const string solution = "Z001Diag.slnx";
const string artifacts = "artifacts/stage-7-rc8";

try
{
    switch (args)
    {
        case ["check"]:
            Check();
            break;
        case ["e18"]:
            Directory.CreateDirectory("artifacts/stage-7-rc8");
            Environment.SetEnvironmentVariable("Z001_E18",Path.GetFullPath("artifacts/stage-7-rc8"));
            Run("restore", solution, "--locked-mode");
            Run("test", solution, "--no-restore", "-c", "Release", "--filter", "FullyQualifiedName~E18Realtime");
            break;
        case ["e13"]:
            Directory.CreateDirectory(artifacts);
            Environment.SetEnvironmentVariable("Z001_E13",Path.GetFullPath(Path.Combine(artifacts,"E-13-full.md")));
            Run("restore", solution, "--locked-mode");
            Run("test", solution, "--no-restore", "-c", "Release", "--filter", "FullyQualifiedName~E13Recording");
            break;
        case ["publish"]:
            Publish();
            break;
        default:
            Console.Error.WriteLine("Usage: build check | e13 | e18 | publish");
            return 2;
    }
    return 0;
}
catch (InvalidOperationException failure)
{
    Console.Error.WriteLine(failure.Message);
    return 1;
}

void Check()
{
    Run("restore", solution, "--locked-mode");
    Run("build", solution, "--no-restore", "-c", "Debug");
    Run("build", solution, "--no-restore", "-c", "Release");
    string results = Path.GetFullPath(Path.Combine(artifacts, "tests", Guid.NewGuid().ToString("N")));
    Directory.CreateDirectory(results);
    string traces = Path.Combine(results, "traces");
    Directory.CreateDirectory(traces);
    Environment.SetEnvironmentVariable("Z001_TRACE_DIR", traces);
    // Created here: in the first check of a new stage no test may rely on another one having made the folder.
    foreach (var (variable, folder) in new[] { ("Z001_SCREENSHOTS", "screenshots"), ("Z001_REPORTS", "reports") })
        Environment.SetEnvironmentVariable(variable, Directory.CreateDirectory(Path.GetFullPath(Path.Combine(artifacts, folder))).FullName);
    Run("test", solution, "--no-build", "-c", "Debug", "--filter", "FullyQualifiedName!~E18Realtime", "--collect", "XPlat Code Coverage",
        "--results-directory", results, "--logger", "trx;LogFileName=tests.trx");
    CheckCoverage(results);
    CheckLicenses();
    var audits = new List<object>();
    foreach (string path in Directory.GetFiles(traces, "*.jsonl").Order())
    {
        string json = Capture("src/Z001Diag.Cli/bin/Debug/net10.0/Z001Diag.Cli.dll", "audit", "--file", path, "--json");
        using var report = JsonDocument.Parse(json);
        audits.Add(new { file = Path.GetRelativePath(results,path), result = report.RootElement.Clone() });
    }
    if (audits.Count == 0) throw new InvalidOperationException("No integration traces produced.");
    File.WriteAllText(Path.Combine(results, "audit.json"), JsonSerializer.Serialize(audits,new JsonSerializerOptions{WriteIndented=true}));
    ReleaseEvidence.Tests(artifacts,results);
    File.WriteAllText(Path.Combine(artifacts,"latest-check.txt"), Path.GetRelativePath(artifacts,results));
    Console.WriteLine($"Audited {audits.Count} traces. Results in {results}");
}

void Publish()
{
    var sums=new List<string>();
    foreach (string rid in new[] { "win-x64", "win-arm64", "linux-x64" })
    {
        string destination = Path.GetFullPath(Path.Combine(artifacts, rid));
        foreach (string project in new[] { "Cli", "Simulator", "App" })
        {
            Run("publish", $"src/Z001Diag.{project}", "-c", "Release", "-r", rid,
                "--self-contained", "true", "-o", Path.Combine(destination, project));
        }

        File.WriteAllText(Path.Combine(destination,"App","portable.flag"),"");
        Directory.CreateDirectory(Path.Combine(destination,"docs"));
        foreach(var lang in new[]{"ru","en"})
            File.Copy($"docs/GUIDE.{lang}.md",Path.Combine(destination,"docs",$"GUIDE.{lang}.md"),true);
        foreach (string document in new[] { "LICENSE", "THIRD_PARTY.md", "README.md", "RELEASE_NOTES.md", "data/LICENSES/polestar4-doip-MIT.txt", "data/LICENSES/Inter.txt", "data/LICENSES/ANGLE.txt" })
        {
            if (File.Exists(document))
                File.Copy(document, Path.Combine(destination, Path.GetFileName(document)), overwrite: true);
        }
        using (var dependencies = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(destination, "Cli", "Z001Diag.Cli.deps.json"))))
        {
            string runtime = dependencies.RootElement.GetProperty("libraries").EnumerateObject()
                .Single(item => item.Name.StartsWith("runtimepack.Microsoft.NETCore.App.Runtime.",StringComparison.Ordinal)).Name;
            string[] identity = runtime["runtimepack.".Length..].Split('/');
            string packagePath = Path.Combine(Environment.GetEnvironmentVariable("NUGET_PACKAGES")!, identity[0].ToLowerInvariant(), identity[1]);
            foreach (string notice in new[] { "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT" })
                File.Copy(Path.Combine(packagePath, notice), Path.Combine(destination, "dotnet-" + notice), true);
        }
        {
            string path = Path.Combine(artifacts, $"z001-diag-{rid}.zip");
            using (FileStream archive = File.Create(path))
                ZipFile.CreateFromDirectory(destination, archive, CompressionLevel.Optimal, includeBaseDirectory: false);
            ReleaseEvidence.VerifyArchive(path,rid,artifacts);
            if(rid.StartsWith("win-",StringComparison.Ordinal)) ReleaseEvidence.VerifyWindows(path,rid,artifacts);
            using var stream=File.OpenRead(path);
            sums.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant()+"  "+Path.GetFileName(path));
        }
    }
    File.WriteAllLines(Path.Combine(artifacts,"SHA256SUMS"),sums);
}

static void CheckCoverage(string results)
{
    var reports = Directory.GetDirectories(results)
        .Where(path => Guid.TryParse(Path.GetFileName(path), out _))
        .SelectMany(path => Directory.GetFiles(path, "coverage.cobertura.xml"))
        .ToArray();
    if (reports.Length != 1)
        throw new InvalidOperationException("Expected one Cobertura coverage report.");
    var report = XDocument.Load(reports[0]);
    var expected = new HashSet<string> { "Z001Diag.Reports", "Z001Diag.Adb", "Z001Diag.App", "Z001Diag.Core", "Z001Diag.Protocols", "Z001Diag.Cli", "Z001Diag.Simulator", "Z001Diag.Storage" };
    foreach (var package in report.Descendants("package"))
    {
        string assembly = (string)package.Attribute("name")!;
        if (!assembly.StartsWith("Z001Diag.", StringComparison.Ordinal) || assembly == "Z001Diag.Tests")
            continue;
        expected.Remove(assembly);
        decimal required = assembly switch
        {
            "Z001Diag.Protocols" => 0.90m,
            "Z001Diag.Core" => 0.80m,
            _ => 0.60m
        };
        decimal covered = (decimal)package.Attribute("line-rate")!;
        Console.WriteLine($"{assembly} {covered:P2} / {required:P0}");
        if (covered < required)
            throw new InvalidOperationException($"Coverage below target for {assembly}.");
        if (assembly == "Z001Diag.Protocols")
        {
            foreach (var guard in package.Descendants("class").Where(item =>
                         ((string)item.Attribute("name")!).EndsWith(".ReadOnlyGuard", StringComparison.Ordinal)))
            {
                if ((decimal)guard.Attribute("line-rate")! < required)
                    throw new InvalidOperationException("ReadOnlyGuard coverage below target.");
            }
        }
    }
    if (expected.Count > 0) throw new InvalidOperationException("Missing coverage: " + string.Join(", ",expected));
    Console.WriteLine($"Coverage: {reports[0]}");
}

static void CheckLicenses()
{
    string packagesFolder = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    var allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "MIT", "BSD-2-Clause", "BSD-3-Clause", "Apache-2.0", "MPL-2.0", "ISC", "Zlib", "CC0-1.0"
    };
    var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (string folder in new[] { "src", "tests", "tools" })
    {
        foreach (string path in Directory.EnumerateFiles(folder, "packages.lock.json", SearchOption.AllDirectories))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (var target in document.RootElement.GetProperty("dependencies").EnumerateObject())
            {
                foreach (var dependency in target.Value.EnumerateObject())
                {
                    if (dependency.Value.TryGetProperty("resolved", out var version))
                    {
                        string resolved = version.GetString()!;
                        packages.TryAdd($"{dependency.Name}/{resolved}", resolved);
                    }
                }
            }
        }
    }
    var notice = File.ReadAllText("THIRD_PARTY.md");
    foreach (var (identifier, version) in packages)
    {
        string name = identifier.Split('/')[0];
        string lower = name.ToLowerInvariant();
        string nuspec = Path.Combine(packagesFolder, lower, version, lower + ".nuspec");
        var metadata = XDocument.Load(nuspec).Descendants().Single(element => element.Name.LocalName == "metadata");
        var licenseElement = metadata.Elements().SingleOrDefault(element => element.Name.LocalName == "license");
        string? license = licenseElement?.Value;
        // Reviewed file licenses are pinned by package, version, path and complete file hash.
        if ((string?)licenseElement?.Attribute("type") == "file" && license == "LICENSE" &&
            identifier == "Avalonia.Angle.Windows.Natives/2.1.27548.20260419" &&
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(
                Path.Combine(packagesFolder, lower, version, license)))) ==
            "54AFF7276217DF9F6B5181613999D208C9E40D2B1D51BF55217837E6871A4A63")
            license = "BSD-3-Clause";
        else if ((string?)licenseElement?.Attribute("type") != "expression" || license is null || !allowed.Contains(license))
            throw new InvalidOperationException($"Review package license for {identifier} ({license ?? "missing"}).");
        if (!notice.Contains($"| {name} | {version} | {license} |", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Document {identifier} ({license}) in THIRD_PARTY.md.");
    }
}

static void Run(params string[] arguments)
{
    var configuration = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
    {
        UseShellExecute = false
    };
    foreach (string argument in arguments)
        configuration.ArgumentList.Add(argument);
    using var process = Process.Start(configuration) ?? throw new InvalidOperationException("Cannot invoke dotnet.");
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"dotnet {arguments[0]} exited with code {process.ExitCode}.");
}


static string Capture(params string[] args)
{
    var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
    { UseShellExecute=false, RedirectStandardOutput=true };
    foreach (string arg in args) start.ArgumentList.Add(arg);
    using var process=Process.Start(start) ?? throw new InvalidOperationException("Cannot invoke dotnet.");
    string result=process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode!=0) throw new InvalidOperationException("Trace audit failed: " + result);
    return result;
}
