using System.Text.RegularExpressions;

namespace ManagedWebEngine.RealSites;

/// <summary>One site of the list: its short name (the folder of its screenshots) and its URL.</summary>
internal sealed record Site(string Name, string Url);

/// <summary>What a step of the acceptance check does (#1490).</summary>
internal enum StepKind
{
    /// <summary>Turns the mouse wheel over the middle of the viewport by Value px (negative: up).</summary>
    Scroll,

    /// <summary>Clicks the middle of the first visible element that matches the CSS selector Value.</summary>
    Click,

    /// <summary>Types the text Value into the focused element, key by key.</summary>
    Type,

    /// <summary>Presses and releases the key Value (a DOM key name: Enter, Tab, Escape, ArrowDown, ...).</summary>
    Key,

    /// <summary>Navigates to the URL Value, as the address bar does.</summary>
    Navigate,

    /// <summary>Waits Value seconds.</summary>
    Wait,
}

/// <summary>One step of a site in the acceptance check: what it does and its argument.</summary>
internal sealed record Step(StepKind Kind, string Value)
{
    /// <summary>The step as it is written in the list.</summary>
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()} {Value}";
}

/// <summary>
/// A site of the acceptance list (<c>tests/acceptance-sites.txt</c>, #1490): its short name and URL as in the site list, the
/// least similarity every screenshot of the engine must reach against Chromium's, and the steps after the load.
/// </summary>
internal sealed record AcceptanceSite(string Name, string Url, double MinSimilarity, IReadOnlyList<Step> Steps)
{
    public Site Site => new(Name, Url);
}

/// <summary>
/// The site list file (<c>tests/real-sites.txt</c>): one site per line, its short name and its URL separated by white space.
/// Blank lines and lines starting with <c>#</c> are skipped. A name is lower-case letters, digits and hyphens, unique in the
/// list; the URL is an absolute http or https URL.
/// </summary>
internal static partial class SiteList
{
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    /// <summary>The least similarity of a site in the acceptance list that names none.</summary>
    public const double DefaultMinSimilarity = 0.6;

    public static IReadOnlyList<Site> Load(string path) => Parse(File.ReadAllText(path));

    public static IReadOnlyList<AcceptanceSite> LoadAcceptance(string path) => ParseAcceptance(File.ReadAllText(path));

    /// <summary>
    /// The acceptance list's text (#1490): a site line as in the site list (short name and URL) with an optional third field
    /// <c>min-similarity=0.6</c> (0 to 1; default <see cref="DefaultMinSimilarity"/>), then its steps, one per line, each
    /// indented by white space: <c>scroll &lt;px&gt;</c>, <c>click &lt;css selector&gt;</c>, <c>type &lt;text&gt;</c>,
    /// <c>key &lt;key&gt;</c>, <c>navigate &lt;url&gt;</c>, <c>wait &lt;seconds&gt;</c>. Blank lines and <c>#</c> comments
    /// (also indented) are skipped. A line that is neither throws a <see cref="FormatException"/>.
    /// </summary>
    public static IReadOnlyList<AcceptanceSite> ParseAcceptance(string text)
    {
        var sites = new List<AcceptanceSite>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (char.IsWhiteSpace(lines[i][0]))
            {
                if (sites.Count == 0)
                {
                    throw new FormatException($"Line {i + 1}: a step before the first site.");
                }

                sites[^1] = sites[^1] with { Steps = [.. sites[^1].Steps, ParseStep(line, i + 1)] };
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var min = DefaultMinSimilarity;
            if (parts.Length == 3)
            {
                const string prefix = "min-similarity=";
                if (!parts[2].StartsWith(prefix, StringComparison.Ordinal)
                    || !double.TryParse(parts[2][prefix.Length..], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out min) || min is < 0 or > 1)
                {
                    throw new FormatException($"Line {i + 1}: expected min-similarity=<0 to 1>, found \"{parts[2]}\".");
                }

                parts = parts[..2];
            }

            var (name, url) = Parse(string.Join(' ', parts), i + 1);
            if (sites.Any(site => site.Name == name))
            {
                throw new FormatException($"Line {i + 1}: the name \"{name}\" is used twice.");
            }

            sites.Add(new AcceptanceSite(name, url, min, []));
        }

        return sites;
    }

    /// <summary>One step line (trimmed); throws a <see cref="FormatException"/> for an unknown or incomplete step.</summary>
    private static Step ParseStep(string line, int number)
    {
        var space = line.IndexOfAny([' ', '\t']);
        var keyword = space < 0 ? line : line[..space];
        var value = space < 0 ? "" : line[(space + 1)..].Trim();
        if (!Enum.TryParse<StepKind>(keyword, ignoreCase: true, out var kind) || !keyword.All(char.IsLower))
        {
            throw new FormatException($"Line {number}: unknown step \"{keyword}\" (scroll, click, type, key, navigate, wait).");
        }

        var valid = kind switch
        {
            StepKind.Scroll => int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var px) && px != 0,
            StepKind.Wait => double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0,
            StepKind.Navigate => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps),
            _ => value.Length > 0,
        };
        return valid
            ? new Step(kind, value)
            : throw new FormatException($"Line {number}: \"{line}\" needs {kind switch
            {
                StepKind.Scroll => "a number of px other than 0",
                StepKind.Wait => "a number of seconds above 0",
                StepKind.Navigate => "an http or https URL",
                StepKind.Click => "a CSS selector",
                StepKind.Type => "a text",
                _ => "a key name",
            }}.");
    }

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

            var (name, url) = Parse(line, i + 1);
            if (sites.Any(site => site.Name == name))
            {
                throw new FormatException($"Line {i + 1}: the name \"{name}\" is used twice.");
            }

            sites.Add(new Site(name, url));
        }

        return sites;
    }

    /// <summary>A site line (trimmed): a short name and a URL; throws a <see cref="FormatException"/> otherwise.</summary>
    private static Site Parse(string line, int number)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            throw new FormatException($"Line {number}: expected a short name and a URL, found \"{line}\".");
        }

        var (name, url) = (parts[0], parts[1]);
        if (!NamePattern().IsMatch(name))
        {
            throw new FormatException($"Line {number}: the name \"{name}\" is not lower-case letters, digits and hyphens.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new FormatException($"Line {number}: \"{url}\" is not an http or https URL.");
        }

        return new Site(name, url);
    }
}
