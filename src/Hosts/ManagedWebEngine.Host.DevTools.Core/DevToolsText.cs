using System.Globalization;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>The texts the inspector shows, the same in every view.</summary>
public static class DevToolsText
{
    /// <summary>The last segment of a URL ("app.js"), "(inline)" for a data: URL.</summary>
    public static string SourceName(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.StartsWith("data:", StringComparison.Ordinal))
        {
            return "(inline)";
        }

        var path = url.Split('?', '#')[0].TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : path;
    }

    /// <summary>"site.css:12", "user agent stylesheet", "style attribute" or the URL's last segment.</summary>
    public static string RuleSource(MatchedCssRule rule)
    {
        if (rule.Origin == CssRuleOrigin.UserAgent)
        {
            return "user agent stylesheet";
        }

        if (rule.Origin == CssRuleOrigin.StyleAttribute)
        {
            return "style attribute";
        }

        var name = SourceName(rule.Source);
        return rule.Line > 0 ? $"{name}:{rule.Line}" : name;
    }

    /// <summary>A declaration's line in a rule: "  color: red;" or "  color: red !important;".</summary>
    public static string Declaration(CssDeclarationEntry declaration)
    {
        return $"  {declaration.Property}: {declaration.Value}{(declaration.Important ? " !important" : "")};";
    }

    /// <summary>A box of the box model: "margin: 120 × 40 at 0, 0".</summary>
    public static string Box(string name, BoxRect rect) =>
        $"{name}: {Number(rect.Width)} × {Number(rect.Height)} at {Number(rect.X)}, {Number(rect.Y)}";

    /// <summary>Text shortened to 120 characters with an ellipsis.</summary>
    public static string Shorten(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length > 120 ? text[..120] + "…" : text;
    }

    /// <summary>A value as the console shows it: strings quoted, numbers and booleans as written, objects by description.</summary>
    public static string Preview(RemoteValue value)
    {
        return value.Type switch
        {
            "undefined" => "undefined",
            "object" when value.Subtype == "null" => "null",
            "string" or "number" or "boolean" or "bigint" => value.Unserializable ?? value.Json ?? value.Description ?? value.Type,
            _ => value.Description ?? value.ClassName ?? value.Json ?? value.Type,
        };
    }

    /// <summary>"512 B", "1.5 kB", "2.3 MB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1000 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1000 * 1000 => (bytes / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + " kB",
        _ => (bytes / 1000d / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>A byte count of the Memory tab: "512 B", "1.5 kB", "2.3 MB", "1.2 GB"; "–" for null (a figure the engine does not know).</summary>
    public static string Bytes(long? bytes) => bytes switch
    {
        null => "–",
        >= 1000L * 1000 * 1000 => (bytes.Value / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
        _ => Size(bytes.Value),
    };

    /// <summary>A count with thousands separators: "12,345".</summary>
    public static string Count(long count) => count.ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>A percentage with one decimal: "0.4 %".</summary>
    public static string Percent(double percent) => percent.ToString("0.0", CultureInfo.InvariantCulture) + " %";

    /// <summary>"12 ms" (never negative).</summary>
    public static string Milliseconds(float ms) => Math.Max(0, ms).ToString("0", CultureInfo.InvariantCulture) + " ms";

    /// <summary>The name of a request: the URL's last path segment with its query ("app.js?v=2"), the host for "/".</summary>
    public static string RequestName(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.StartsWith("data:", StringComparison.Ordinal))
        {
            return url.Length > 40 ? url[..40] + "…" : url;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : uri.IsFile ? uri.LocalPath : uri.Host;
        return name + uri.Query;
    }

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
