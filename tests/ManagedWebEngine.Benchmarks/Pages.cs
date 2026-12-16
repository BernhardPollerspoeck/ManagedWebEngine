using System.Text;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The benchmark inputs: every reference page under tests/reference-pages, and large pages generated in code (no large
/// fixtures in the repository), written to a temporary folder so every phase and the full render read the same files.
/// </summary>
internal static class Pages
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Files = new(Collect);

    /// <summary>The page names: "&lt;feature&gt;/&lt;page&gt;" for reference pages, "generated/&lt;name&gt;" for generated ones.</summary>
    public static IEnumerable<string> Names => Files.Value.Keys;

    /// <summary>The path of a page's HTML file.</summary>
    public static string PathOf(string name) => Files.Value[name];

    private static IReadOnlyDictionary<string, string> Collect()
    {
        var pages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var root = Path.Combine(RepositoryRoot(), "tests", "reference-pages");
        foreach (var file in Directory.EnumerateFiles(root, "*.html", SearchOption.AllDirectories))
        {
            pages[$"{Path.GetFileName(Path.GetDirectoryName(file))}/{Path.GetFileNameWithoutExtension(file)}"] = file;
        }

        var folder = Path.Combine(Path.GetTempPath(), "mwe-benchmarks");
        Directory.CreateDirectory(folder);
        foreach (var (name, html) in Generated())
        {
            var file = Path.Combine(folder, name + ".html");
            File.WriteAllText(file, html);
            pages["generated/" + name] = file;
        }

        return pages;
    }

    private static IEnumerable<(string Name, string Html)> Generated()
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><title>Paragraphs</title></head><body>");
        for (var i = 0; i < 10_000; i++)
        {
            html.Append("<p>Paragraph ").Append(i).Append(" with some <b>bold</b> and <i>italic</i> words that wrap.</p>");
        }

        yield return ("paragraphs-10000", html.Append("</body></html>").ToString());

        html.Clear().Append("<!DOCTYPE html><html><head><title>Table</title>")
            .Append("<style>td { border: 1px solid #888; padding: 2px 4px; }</style></head><body><table>");
        for (var row = 0; row < 2_000; row++)
        {
            html.Append("<tr><td>").Append(row).Append("</td><td>Name ").Append(row).Append("</td><td>")
                .Append(row * 17 % 1000).Append(".00</td><td>Status</td></tr>");
        }

        yield return ("table-2000-rows", html.Append("</table></body></html>").ToString());

        const int depth = 200;
        html.Clear().Append("<!DOCTYPE html><html><head><title>Nesting</title>")
            .Append("<style>div { padding-left: 1px; border-left: 1px solid #ccc; }</style></head><body>");
        for (var i = 0; i < depth; i++)
        {
            html.Append("<div>Level ").Append(i);
        }

        for (var i = 0; i < depth; i++)
        {
            html.Append("</div>");
        }

        yield return ("deep-nesting-200", html.Append("</body></html>").ToString());

        html.Clear().Append("<!DOCTYPE html><html><head><title>Rules</title><style>");
        for (var i = 0; i < 5_000; i++)
        {
            html.Append(".c").Append(i).Append(" { color: rgb(").Append(i % 256).Append(", 0, 0); margin-top: ")
                .Append(i % 7).Append("px; }\n");
        }

        html.Append("</style></head><body>");
        for (var i = 0; i < 500; i++)
        {
            html.Append("<p class=\"c").Append(i * 10).Append("\">Rule ").Append(i * 10).Append("</p>");
        }

        yield return ("rules-5000", html.Append("</body></html>").ToString());
    }

    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ManagedWebEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("ManagedWebEngine.slnx not found above the benchmark's output folder.");
    }
}
