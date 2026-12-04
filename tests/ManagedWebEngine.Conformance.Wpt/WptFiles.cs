namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>Which vendored files are tests, which are never run, and the directory a test is counted under.</summary>
internal static class WptFiles
{
    // As in the WPT manifest: files in support, reference and resources folders and *-ref / *-notref files are never tests.
    public static bool IsSupportFile(string relative)
    {
        var parts = relative.Split('/');
        var name = Path.GetFileNameWithoutExtension(parts[^1]);
        return parts[..^1].Any(part => part is "support" or "reference" or "references" or "resources")
            || name.EndsWith("-ref", StringComparison.Ordinal) || name.EndsWith("-notref", StringComparison.Ordinal);
    }

    // Never run, even if vendored: .sub. pages need the WPT server's template substitution ({{host}}, ?pipe=...), which
    // the static server does not do, and tentative tests check behaviour that is not specified yet.
    public static bool IsLeftOut(string relative) =>
        relative.Contains(".sub.", StringComparison.Ordinal) || relative.Contains("tentative", StringComparison.Ordinal);

    // css/CSS2/<chapter> for CSS 2, css/<spec> for the other specs, the top folder for a test directly in it (url, IndexedDB).
    public static string Area(string test)
    {
        var parts = test.Split('/');
        return string.Join('/', parts.Take(Math.Min(parts.Length - 1, parts.Length > 3 && parts[1] == "CSS2" ? 3 : 2)));
    }
}
