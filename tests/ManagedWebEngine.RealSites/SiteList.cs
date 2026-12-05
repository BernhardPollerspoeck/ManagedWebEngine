using System.Text.RegularExpressions;

namespace ManagedWebEngine.RealSites;

/// <summary>One site of the list: its short name (the folder of its screenshots) and its URL.</summary>
internal sealed record Site(string Name, string Url);

/// <summary>
/// The site list file (<c>tests/real-sites.txt</c>): one site per line, its short name and its URL separated by white space.
/// Blank lines and lines starting with <c>#</c> are skipped. A name is lower-case letters, digits and hyphens, unique in the
/// list; the URL is an absolute http or https URL.
/// </summary>
internal static partial class SiteList
{
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    public static IReadOnlyList<Site> Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>The sites of the list's text, in their order; a line that is not a site throws a <see cref="FormatException"/>.</summary>
    public static IReadOnlyList<Site> Parse(string text)
    {
        var sites = new List<Site>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                throw new FormatException($"Line {i + 1}: expected a short name and a URL, found \"{line}\".");
            }

            var (name, url) = (parts[0], parts[1]);
            if (!NamePattern().IsMatch(name))
            {
                throw new FormatException($"Line {i + 1}: the name \"{name}\" is not lower-case letters, digits and hyphens.");
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new FormatException($"Line {i + 1}: \"{url}\" is not an http or https URL.");
            }

            if (sites.Any(site => site.Name == name))
            {
                throw new FormatException($"Line {i + 1}: the name \"{name}\" is used twice.");
            }

            sites.Add(new Site(name, url));
        }

        return sites;
    }
}
