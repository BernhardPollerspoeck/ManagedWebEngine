using System.Xml.Linq;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>The project dependency graph and its rules (design section 6), read from the project files.</summary>
public sealed class DependencyRuleTests
{
    // Section 6: the exact references of Dom and every abstraction project.
    private static readonly Dictionary<string, string[]> ContractGraph = new()
    {
        ["ManagedWebEngine.Dom"] = [],
        ["ManagedWebEngine.Net.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Html.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Css.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Text.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Images.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Paint.Abstractions"] =
            ["ManagedWebEngine.Dom", "ManagedWebEngine.Text.Abstractions", "ManagedWebEngine.Images.Abstractions"],
        ["ManagedWebEngine.Layout.Abstractions"] =
        [
            "ManagedWebEngine.Dom", "ManagedWebEngine.Css.Abstractions", "ManagedWebEngine.Text.Abstractions",
            "ManagedWebEngine.Images.Abstractions", "ManagedWebEngine.Paint.Abstractions",
        ],
        ["ManagedWebEngine.Script.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Host.Abstractions"] = [],
    };

    private static readonly Dictionary<string, Project> Projects = LoadProjects();

    [Fact]
    public void Dom_and_every_abstraction_project_exist_and_reference_exactly_the_designed_projects()
    {
        foreach (var (name, expected) in ContractGraph)
        {
            Assert.True(Projects.TryGetValue(name, out var project), $"{name} is missing");
            Assert.Equal(expected.Order(), project.ProjectReferences.Order());
        }
    }

    [Fact]
    public void Dom_and_abstraction_projects_reference_no_package()
    {
        var offenders = Projects.Values
            .Where(p => p.Name == "ManagedWebEngine.Dom" || p.Name.EndsWith(".Abstractions", StringComparison.Ordinal))
            .Where(p => p.PackageReferences.Count > 0)
            .Select(p => $"{p.Name}: {string.Join(", ", p.PackageReferences)}");

        Assert.Empty(offenders);
    }

    [Fact]
    public void Core_references_only_dom_and_abstractions()
    {
        var core = Projects["ManagedWebEngine.Core"];

        Assert.Empty(core.PackageReferences);
        Assert.All(core.ProjectReferences, name => Assert.True(IsContract(name), name));
    }

    [Fact]
    public void Ipc_references_only_the_host_contract_and_no_package_and_the_renderer_is_a_composition_root()
    {
        var ipc = Projects["ManagedWebEngine.Ipc"];
        var renderer = Projects["ManagedWebEngine.Renderer"];

        Assert.Equal(["ManagedWebEngine.Host.Abstractions"], ipc.ProjectReferences);
        Assert.Empty(ipc.PackageReferences);
        Assert.False(ipc.IsHost);
        Assert.True(renderer.IsHost);
        Assert.Contains("ManagedWebEngine.Ipc", renderer.ProjectReferences);
        Assert.Contains("ManagedWebEngine.Core", renderer.ProjectReferences);
    }

    [Fact]
    public void Implementations_reference_only_dom_and_abstractions()
    {
        var implementations = Projects.Values.Where(p => !IsContract(p.Name) && p.Name != "ManagedWebEngine.Core" && !p.IsHost);

        Assert.All(implementations, project =>
            Assert.All(project.ProjectReferences, name => Assert.True(IsContract(name), $"{project.Name} -> {name}")));
    }

    private static bool IsContract(string name) =>
        name == "ManagedWebEngine.Dom" || name.EndsWith(".Abstractions", StringComparison.Ordinal);

    private static Dictionary<string, Project> LoadProjects()
    {
        var src = Path.Combine(ContractAssemblies.RepositoryRoot(), "src");
        return Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories)
            .Select(Project.Load)
            .ToDictionary(p => p.Name);
    }

    private sealed record Project(string Name, bool IsHost, IReadOnlyList<string> ProjectReferences, IReadOnlyList<string> PackageReferences)
    {
        public static Project Load(string path)
        {
            var xml = XDocument.Load(path);
            var projectReferences = xml.Descendants("ProjectReference")
                .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
                .ToList();
            var packageReferences = xml.Descendants("PackageReference").Select(e => e.Attribute("Include")!.Value).ToList();
            // Hosts, tools (the MCP server) and the renderer program are composition roots: they may name implementations.
            var isHost = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))) is "Hosts" or "Tooling"
                || Path.GetFileNameWithoutExtension(path) == "ManagedWebEngine.Renderer";
            return new Project(Path.GetFileNameWithoutExtension(path), isHost, projectReferences, packageReferences);
        }
    }
}
