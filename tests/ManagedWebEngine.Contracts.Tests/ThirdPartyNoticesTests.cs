using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>
/// THIRD-PARTY-NOTICES.md lists every third-party NuGet package with version, licence, source and copyright. These tests
/// fail when a package of Directory.Packages.props, or one the restored src projects resolve (direct or transitive, from
/// their project.assets.json), has no row, when a shipped package's version differs, or when a licence is not allowed.
/// </summary>
public sealed partial class ThirdPartyNoticesTests
{
    // CLAUDE.md: MIT, BSD, Apache; MS-PL only for Svg.Custom (#1156).
    private static readonly HashSet<string> AllowedLicences =
        new(["MIT", "BSD-2-Clause", "BSD-3-Clause", "Apache-2.0"], StringComparer.Ordinal);

    private static readonly Dictionary<string, string> LicenceExceptions =
        new(StringComparer.OrdinalIgnoreCase) { ["Svg.Custom"] = "MS-PL" };

    private static readonly string Root = FindRoot();

    private sealed record Entry(string Package, string[] Versions, string Licence, string Source, string Copyright, bool TestOnly);

    // A row whose first cell is only a backticked id (the rows of the vendored data name paths and more).
    [GeneratedRegex(@"^\| `[^`]+` \|")]
    private static partial Regex PackageCell();

    [GeneratedRegex(@"^\| `(?<id>[^`]+)` \| (?<versions>[^|]+?) \| (?<licence>[^|]+?) \| (?<source>[^|]+?) \| (?<copyright>[^|]+?) \|$")]
    private static partial Regex PackageRow();

    [Fact]
    public void Every_package_row_has_version_licence_source_and_copyright()
    {
        var packageLines = File.ReadLines(NoticesPath).Where(l => PackageCell().IsMatch(l)).ToList();

        Assert.NotEmpty(packageLines);
        var malformed = packageLines.Where(l => !PackageRow().IsMatch(l)).ToList();
        Assert.Empty(malformed);
        var withoutSource = Entries().Where(e => !e.Source.StartsWith("https://", StringComparison.Ordinal)).Select(e => e.Package).ToList();
        Assert.Empty(withoutSource);
    }

    [Fact]
    public void Every_package_of_Directory_Packages_props_has_an_entry()
    {
        var listed = Entries().Select(e => e.Package).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var central = XDocument.Load(Path.Combine(Root, "Directory.Packages.props"))
            .Descendants("PackageVersion").Select(p => (string)p.Attribute("Include")!);

        var missing = central.Where(id => !listed.Contains(id)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_package_the_src_projects_resolve_has_a_shipped_entry_with_its_version()
    {
        var shipped = Entries().Where(e => !e.TestOnly).ToDictionary(e => e.Package, StringComparer.OrdinalIgnoreCase);
        var resolved = ResolvedSrcPackages();
        Assert.NotEmpty(resolved); // restore the solution first

        var missing = new List<string>();
        foreach (var (id, version) in resolved)
        {
            if (!shipped.TryGetValue(id, out var entry))
                missing.Add($"{id} {version}: no entry in the shipped section");
            else if (!entry.Versions.Contains(version, StringComparer.Ordinal))
                missing.Add($"{id}: resolved {version}, listed {string.Join(", ", entry.Versions)}");
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Every_licence_is_on_the_allowed_list()
    {
        var offenders = Entries()
            .Where(e => !(AllowedLicences.Contains(e.Licence)
                          || (LicenceExceptions.TryGetValue(e.Package, out var allowed) && allowed == e.Licence)))
            .Select(e => $"{e.Package}: {e.Licence}");

        Assert.Empty(offenders);
    }

    private static string NoticesPath => Path.Combine(Root, "THIRD-PARTY-NOTICES.md");

    private static List<Entry> Entries()
    {
        var entries = new List<Entry>();
        var testOnly = false;
        foreach (var line in File.ReadLines(NoticesPath))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
                testOnly = line.StartsWith("## Test-only", StringComparison.Ordinal);
            var m = PackageRow().Match(line);
            if (!m.Success) continue;
            entries.Add(new Entry(
                m.Groups["id"].Value,
                m.Groups["versions"].Value.Split(", "),
                m.Groups["licence"].Value,
                m.Groups["source"].Value,
                m.Groups["copyright"].Value,
                testOnly));
        }
        return entries;
    }

    /// <summary>The id and version of every package in every target of every restored src project's assets file.</summary>
    private static List<(string Id, string Version)> ResolvedSrcPackages()
    {
        var result = new HashSet<(string, string)>();
        var assetFiles = Directory.EnumerateFiles(Path.Combine(Root, "src"), "project.assets.json", SearchOption.AllDirectories);
        foreach (var file in assetFiles)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var target in doc.RootElement.GetProperty("targets").EnumerateObject())
                foreach (var library in target.Value.EnumerateObject())
                {
                    if (library.Value.GetProperty("type").GetString() != "package") continue;
                    var slash = library.Name.IndexOf('/');
                    result.Add((library.Name[..slash], library.Name[(slash + 1)..]));
                }
        }
        return [.. result];
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ManagedWebEngine.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("ManagedWebEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
