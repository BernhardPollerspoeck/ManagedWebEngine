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
