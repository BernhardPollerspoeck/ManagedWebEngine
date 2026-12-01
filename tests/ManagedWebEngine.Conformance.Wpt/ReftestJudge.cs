namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>The pixel difference of two renderings: the largest per-channel difference and the number of pixels that differ.</summary>
internal readonly record struct PixelDifference(int MaxDifference, int Pixels)
{
    public bool Identical => Pixels == 0;
}

/// <summary>
/// Decides a reftest the way WPT does: if a page has match references, at least one must match; every mismatch
/// reference must differ. A reference that has references itself (a chain) must pass in turn.
/// </summary>
internal static class ReftestJudge
{
    /// <summary>
    /// Whether <paramref name="url"/> passes. <paramref name="load"/> gives a page's links (by absolute URL),
    /// <paramref name="resolve"/> makes an href absolute against a page URL, and <paramref name="compare"/> renders and
    /// compares two pages. A cycle in a chain counts as passed at the point where it closes.
    /// </summary>
    public static bool Passes(string url, Func<string, ReftestPage> load, Func<string, string, string> resolve,
        Func<string, string, PixelDifference> compare) =>
        Passes(url, load, resolve, compare, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Whether a difference counts as equal under the page's fuzzy range for that reference (none: identical).</summary>
    public static bool Equal(PixelDifference difference, Fuzzy? fuzzy) =>
        difference.Identical || (fuzzy is not null && fuzzy.Allows(difference.MaxDifference, difference.Pixels));

    private static bool Passes(string url, Func<string, ReftestPage> load, Func<string, string, string> resolve,
        Func<string, string, PixelDifference> compare, HashSet<string> chain)
    {
        if (!chain.Add(url))
        {
            return true;
        }

        try
        {
            var page = load(url);
            bool Holds(ReferenceLink link)
            {
                var reference = resolve(url, link.Href);
                var equal = Equal(compare(url, reference), page.FuzzyFor(link.Href));
                var ok = link.Relation == Relation.Match ? equal : !equal;
                return ok && (!load(reference).IsReftest || Passes(reference, load, resolve, compare, chain));
            }

            var matches = page.References.Where(r => r.Relation == Relation.Match).ToList();
            return (matches.Count == 0 || matches.Any(Holds))
                && page.References.Where(r => r.Relation == Relation.Mismatch).All(Holds);
        }
        finally
        {
            chain.Remove(url);
        }
    }
}
