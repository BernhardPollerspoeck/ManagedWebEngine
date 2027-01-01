using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Html;

/// <summary>The HTML parser. Synchronous and CPU-bound; never throws on markup.</summary>
public interface IHtmlParser
{
    /// <summary>Bytes plus encoding hint in, finished Document out.</summary>
    HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options);

    /// <summary>The HTML fragment parsing algorithm (innerHTML later; html5lib "document-fragment" tests now).</summary>
    IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options);

    /// <summary>
    /// A document from a string (DOMParser, Document.parseHTMLUnsafe): the text is parsed as it is, with no encoding step;
    /// the character set is UTF-8 and a leading U+FEFF is dropped, as the byte parse of its UTF-8 does (#1621).
    /// </summary>
    HtmlParseResult ParseDocument(string html, in HtmlParseOptions options)
    {
        var result = ParseDocument(System.Text.Encoding.UTF8.GetBytes(html), options with { TransportEncoding = "utf-8" });
        if (options.ScriptsAlreadyStarted)
        {
            MarkScriptsStarted(result.Document);
        }

        return result;
    }

    /// <summary>
    /// The fragment parsing algorithm straight into <paramref name="target"/> (innerHTML, insertAdjacentHTML,
    /// setHTMLUnsafe): the parsed nodes become its children, appended after any it has (#1621).
    /// </summary>
    void ParseFragment(string markup, Element context, DocumentFragment target, in HtmlParseOptions options)
    {
        foreach (var node in ParseFragment(markup, context, options))
        {
            if (options.ScriptsAlreadyStarted)
            {
                MarkScriptsStarted(node);
            }

            target.AppendChild(node);
        }
    }

    private static void MarkScriptsStarted(Node node)
    {
        if (node is Element { LocalName: "script" } script)
        {
            script.ScriptStarted = true;
        }

        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            MarkScriptsStarted(child);
        }
    }
}

public readonly record struct HtmlParseOptions(Url DocumentUrl)
{
    /// <summary>Charset label from Content-Type, e.g. "iso-8859-1".</summary>
    public string? TransportEncoding { get; init; }

    /// <summary>
    /// HTML "scripting is enabled" of the document being parsed: with it, &lt;noscript&gt; content is raw text, not markup.
    /// A document parse puts it on <see cref="Document.ScriptingEnabled"/>; a fragment parse takes the context element's
    /// document's. Off for documents without a browsing context (DOMParser, Document.parseHTMLUnsafe).
    /// </summary>
    public bool ScriptingEnabled { get; init; }

    /// <summary>
    /// The fragment parser's "allow declarative shadow roots" (HTML 13.4): a <c>&lt;template shadowrootmode&gt;</c> in
    /// the markup attaches a shadow root to its parent (<c>setHTMLUnsafe</c>); off for <c>innerHTML</c> and the other
    /// fragment paths, where it stays a template. A document parse always allows them.
    /// </summary>
    public bool AllowDeclarativeShadowRoots { get; init; }

    /// <summary>
    /// Every script element of the result is "already started" (HTML): markup a script parsed (innerHTML, DOMParser, ...)
    /// never runs its scripts, also once moved into a shown document. Set as the elements are created, no extra walk.
    /// </summary>
    public bool ScriptsAlreadyStarted { get; init; }

    /// <summary>Fill <see cref="HtmlParseResult.Errors"/>.</summary>
    public bool CollectErrors { get; init; }
}

public sealed record HtmlParseResult(Document Document, string Encoding, EncodingConfidence Confidence)
{
    public IReadOnlyList<HtmlParseError> Errors { get; init; } = [];
}

public enum EncodingConfidence : byte { Tentative, Certain, Irrelevant }

/// <summary>A parse error with its WHATWG code, e.g. "eof-in-tag".</summary>
public readonly record struct HtmlParseError(int Line, int Column, string Code);
