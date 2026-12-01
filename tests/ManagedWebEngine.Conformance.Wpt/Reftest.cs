using System.Text.RegularExpressions;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>Whether a page must look the same as a reference (rel=match) or different from it (rel=mismatch).</summary>
internal enum Relation
{
    Match,
    Mismatch,
}

/// <summary>One <c>&lt;link rel=match|mismatch&gt;</c> of a page; <see cref="Href"/> as written, relative to the page.</summary>
internal sealed record ReferenceLink(Relation Relation, string Href);

/// <summary>
/// What the runner reads from a page: its reference links, its fuzzy metas, and whether it needs JavaScript
/// (a <c>&lt;script&gt;</c> or testharness.js), which the engine does not run yet.
/// </summary>
internal sealed partial record ReftestPage(IReadOnlyList<ReferenceLink> References, IReadOnlyList<Fuzzy> Fuzzy, bool NeedsJavaScript)
{
    public bool IsReftest => References.Count > 0;

    public static ReftestPage Parse(string html)
    {
        var references = new List<ReferenceLink>();
        var fuzzy = new List<Fuzzy>();
        foreach (Match tag in TagPattern().Matches(html))
        {
            var attributes = Attributes(tag.Groups["attributes"].Value);
            if (tag.Groups["name"].Value.Equals("link", StringComparison.OrdinalIgnoreCase))
            {
                var rel = attributes.GetValueOrDefault("rel")?.Trim().ToLowerInvariant();
                if (rel is "match" or "mismatch" && attributes.GetValueOrDefault("href") is { } href)
                {
                    references.Add(new ReferenceLink(rel == "match" ? Relation.Match : Relation.Mismatch, href.Trim()));
                }
            }
            else if (string.Equals(attributes.GetValueOrDefault("name"), "fuzzy", StringComparison.OrdinalIgnoreCase)
                && attributes.GetValueOrDefault("content") is { } content
                && Wpt.Fuzzy.Parse(content) is { } parsed)
            {
                fuzzy.Add(parsed);
            }
        }

        return new ReftestPage(references, fuzzy, ScriptPattern().IsMatch(html));
    }

    /// <summary>The fuzzy range for <paramref name="href"/>: the one named for it, else the unnamed one, else null (exact).</summary>
    public Fuzzy? FuzzyFor(string href) =>
        Fuzzy.FirstOrDefault(f => f.Reference == href) ?? Fuzzy.FirstOrDefault(f => f.Reference is null);

    private static Dictionary<string, string> Attributes(string text)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in AttributePattern().Matches(text))
        {
            var value = attribute.Groups["dq"].Success ? attribute.Groups["dq"].Value
                : attribute.Groups["sq"].Success ? attribute.Groups["sq"].Value
                : attribute.Groups["bare"].Value;
            attributes.TryAdd(attribute.Groups["name"].Value, System.Net.WebUtility.HtmlDecode(value));
        }

        return attributes;
    }

    [GeneratedRegex(@"<(?<name>link|meta)\b(?<attributes>[^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"(?<name>[^\s=/>""']+)(?:\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s>""']+)))?")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"<script\b|testharness", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptPattern();
}
