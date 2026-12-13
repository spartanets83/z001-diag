using System.Xml.Linq;

namespace Z001Diag.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void ProductionProjectsRespectDependencyDirection()
    {
        Dictionary<string, string[]> allowed = new()
        {
            ["Protocols"] = [],
            ["Core"] = ["Protocols"],
            ["Storage"] = ["Protocols"],
            ["Reports"] = ["Core", "Storage"],
            ["Adb"] = ["Protocols"],
            ["App"] = ["Protocols", "Core", "Storage", "Reports", "Adb", "Simulator"],
            ["Cli"] = ["Protocols", "Core", "Storage", "Reports", "Adb"],
            ["Simulator"] = ["Protocols", "Core", "Storage"]
        };
        string projectDirectory = Path.Combine(AppContext.BaseDirectory, "Projects");
        string[] projects = Directory.GetFiles(projectDirectory, "*.csproj");
        Assert.Equal(allowed.Keys.Order(), projects.Select(ProjectName).Order());
        foreach (string project in projects)
        {
            var document = XDocument.Load(project);
            foreach (var reference in document.Descendants("ProjectReference"))
            {
                var path = Assert.IsType<XAttribute>(reference.Attribute("Include")).Value;
                Assert.Contains(ProjectName(path.Replace('\\', '/')), allowed[ProjectName(project)]);
            }
        }
    }

    private static string ProjectName(string path) => Path.GetFileNameWithoutExtension(path)["Z001Diag.".Length..];
}
