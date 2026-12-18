using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Editing;

/// <summary>
/// Cleans pasted HTML before it goes into an editing host (#1423), as Chrome's paste sanitization does (Blink's
/// "disallow scripting and plugin content"): the formatting stays, scripts, style sheets, document-level and embedding
/// elements (head, meta, link, base, title, iframe, frame, object, embed, applet, template, noscript), event handler
/// attributes (on*), srcdoc, and <c>javascript:</c> and <c>vbscript:</c> URLs go; so do comments (CF_HTML's fragment
/// markers among them).
/// </summary>
internal static class PasteSanitizer
{
    private static readonly HashSet<string> RemovedElements =
    [
        "script", "style", "link", "meta", "base", "title", "head", "noscript", "template", "iframe", "frame", "frameset", "object",
        "embed", "applet", "portal",
    ];

    // The attributes that hold a URL (HTML's URL-valued content attributes, SVG's href and xlink:href).
    private static readonly HashSet<string> UrlAttributes =
    [
        "href", "src", "action", "formaction", "background", "cite", "data", "poster", "codebase", "lowsrc", "dynsrc", "longdesc",
        "ping", "manifest", "xlink:href",
    ];

    /// <summary>Removes the dangerous nodes and attributes from <paramref name="root"/>'s descendants, in place.</summary>
    public static void Sanitize(Node root)
    {
        var child = root.FirstChild;
        while (child is not null)
        {
            var next = child.NextSibling;
            switch (child)
            {
                case Comment or ProcessingInstruction:
                    root.RemoveChild(child);
                    break;
                case Element element when RemovedElements.Contains(element.LocalName):
                    root.RemoveChild(element);
                    break;
                case Element element:
                    SanitizeAttributes(element);
                    Sanitize(element);
                    break;
            }

            child = next;
        }
    }

    private static void SanitizeAttributes(Element element)
    {
        var removed = new List<string>();
        foreach (var attribute in element.Attributes)
        {
            var name = attribute.QualifiedName.ToLowerInvariant();
            if (name.StartsWith("on", StringComparison.Ordinal) || name == "srcdoc"
                || (UrlAttributes.Contains(name) && IsScriptUrl(attribute.Value)))
            {
                removed.Add(attribute.QualifiedName);
            }
        }

        foreach (var name in removed)
        {
            element.RemoveAttribute(name);
        }
    }

    // A javascript: or vbscript: URL as the URL parser reads it: leading C0 controls and spaces, and tabs and line feeds
    // anywhere, do not count.
    private static bool IsScriptUrl(string value)
    {
        var scheme = new string([.. value.TrimStart((char[])[.. Enumerable.Range(0, 0x21).Select(c => (char)c)])
            .Where(c => c is not ('\t' or '\n' or '\r')).Take(11)]).ToLowerInvariant();
        return scheme.StartsWith("javascript:", StringComparison.Ordinal) || scheme.StartsWith("vbscript:", StringComparison.Ordinal);
    }
}
