using System.Net;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>The <c>// META:</c> lines at the top of an <c>.any.js</c> or <c>.window.js</c> test, as wptserve reads them.</summary>
internal sealed record ScriptMetadata(string? Title, string? Timeout, IReadOnlyList<string> Scripts, IReadOnlyList<string> Variants,
    IReadOnlyList<string> Globals);

/// <summary>
/// The <c>.any.js</c> and <c>.window.js</c> tests (window variants only): the META lines, the test pages wptserve generates
/// for them (<c>name.any.html</c>, <c>name.window.html</c>, one per variant) and the wrapper page itself, as wptserve's
/// AnyHtmlHandler and WindowHandler write it.
/// </summary>
internal static partial class ScriptTest
{
    // wptserve's js_meta_re; the META lines end at the first line that is not one.
    [GeneratedRegex(@"^//\s*META:\s*(\w*)=(.*)$")]
    private static partial Regex MetaLine();

    public static bool IsScriptTest(string relative) =>
        relative.EndsWith(".any.js", StringComparison.Ordinal) || relative.EndsWith(".window.js", StringComparison.Ordinal);

    public static ScriptMetadata ParseMetadata(string script)
    {
        string? title = null, timeout = null;
        List<string> scripts = [], variants = [], globals = [];
        foreach (var line in script.Split('\n'))
        {
            var match = MetaLine().Match(line.TrimEnd('\r'));
            if (!match.Success)
            {
                break;
            }

            var value = match.Groups[2].Value;
            switch (match.Groups[1].Value)
            {
                case "title":
                    title = value;
                    break;
                case "timeout":
                    timeout = value;
                    break;
                case "script":
                    scripts.Add(value);
                    break;
                case "variant":
                    variants.Add(value);
                    break;
                case "global":
                    globals.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
            }
        }

        return new ScriptMetadata(title, timeout, scripts, variants, globals);
    }

    /// <summary>
    /// The window test pages of a script test (relative to the WPT root): <c>name.any.html</c> or <c>name.window.html</c>,
    /// once per variant; none for an <c>.any.js</c> test whose globals leave the window out (worker only).
    /// </summary>
    public static IReadOnlyList<string> TestPages(string relative, ScriptMetadata metadata)
    {
        var any = relative.EndsWith(".any.js", StringComparison.Ordinal);
        if (any && metadata.Globals.Count > 0 && !metadata.Globals.Any(global => global is "window" or "default"))
        {
            return [];
        }

        var page = relative[..^".js".Length] + ".html";
        return metadata.Variants.Count == 0 ? [page] : [.. metadata.Variants.Select(variant => page + variant)];
    }

    /// <summary>The script a requested wrapper page stands for (<c>a.any.html</c> to <c>a.any.js</c>), or null.</summary>
    public static string? ScriptOf(string path) =>
        path.EndsWith(".any.html", StringComparison.Ordinal) || path.EndsWith(".window.html", StringComparison.Ordinal)
            ? path[..^".html".Length] + ".js"
            : null;

    /// <summary>The wrapper page of a script test; <paramref name="scriptPath"/> is its absolute URL path (<c>/url/a.any.js</c>).</summary>
    public static string Wrapper(string scriptPath, ScriptMetadata metadata)
    {
        var meta = new List<string>();
        if (metadata.Timeout == "long")
        {
            meta.Add("<meta name=\"timeout\" content=\"long\">");
        }

        if (metadata.Title is not null)
        {
            meta.Add($"<title>{WebUtility.HtmlEncode(metadata.Title)}</title>");
        }

        var global = scriptPath.EndsWith(".any.js", StringComparison.Ordinal)
            ? """
              <script>
              self.GLOBAL = {
                isWindow: function() { return true; },
                isWorker: function() { return false; },
                isShadowRealm: function() { return false; },
              };
              </script>

              """
            : string.Empty;
        var scripts = string.Concat(metadata.Scripts.Select(script => $"<script src=\"{WebUtility.HtmlEncode(script)}\"></script>\n"));
        return "<!doctype html>\n<meta charset=utf-8>\n"
            + string.Concat(meta.Select(line => line + "\n"))
            + global
            + "<script src=\"/resources/testharness.js\"></script>\n"
            + "<script src=\"/resources/testharnessreport.js\"></script>\n"
            + scripts
            + "<div id=log></div>\n"
            + $"<script src=\"{WebUtility.HtmlEncode(scriptPath)}\"></script>\n";
    }
}
