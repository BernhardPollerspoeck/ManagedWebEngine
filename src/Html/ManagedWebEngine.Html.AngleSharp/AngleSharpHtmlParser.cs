using AngleSharp.Dom.Events;
using AngleSharp.Html.Construction;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using ManagedWebEngine.Dom;
using AsDom = AngleSharp.Dom;

namespace ManagedWebEngine.Html.AngleSharp;

/// <summary>
/// <see cref="IHtmlParser"/> on top of AngleSharp. AngleSharp builds its own tree; the parser converts it into our
/// DOM and drops it (design section 4.2). No AngleSharp type leaves this class.
/// </summary>
public sealed class AngleSharpHtmlParser : IHtmlParser
{
    // The AngleSharp parsers of this thread (#1621): a parser and its browsing context are made once per thread and
    // scripting state and reused by every parse on it, so DOMParser and innerHTML pay only for the parse. AngleSharp's
    // parser is not meant for concurrent parses; one set per thread keeps it thread-safe without a lock.
    [ThreadStatic]
    private static ThreadParsers? t_parsers;

    public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
    {
        var sniffed = EncodingSniffer.Sniff(bytes, options.TransportEncoding);
        var text = sniffed.Encoding.GetString(bytes[sniffed.BomLength..]);
        return ParseText(text, options, sniffed.Name, sniffed.Confidence);
    }

    public HtmlParseResult ParseDocument(string html, in HtmlParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(html);
        // As the byte parse of the string's UTF-8: a leading U+FEFF is the byte order mark and is dropped.
        var text = html.Length > 0 && html[0] == '\uFEFF' ? html[1..] : html;
        return ParseText(text, options, "UTF-8", EncodingConfidence.Certain);
    }

    public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options)
    {
        var holder = context.NodeDocument.CreateDocumentFragment();
        ParseFragment(markup, context, holder, options);
        var result = new List<Node>(holder.ChildNodes.Count);
        while (holder.FirstChild is { } first)
        {
            result.Add(holder.RemoveChild(first));
        }

        return result;
    }

    public void ParseFragment(string markup, Element context, DocumentFragment target, in HtmlParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(markup);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(target);

        var parsers = t_parsers ??= new ThreadParsers();
        var parser = parsers.Parser(options.ScriptingEnabled);
        var parsed = parser.ParseFragment(markup, parsers.Context(parser, context));
        var shadowRoots = new DeclarativeShadowRoots { FromTemplates = options.AllowDeclarativeShadowRoots };
        var converter = new DomConverter(context.NodeDocument, shadowRoots, options.ScriptsAlreadyStarted);
        foreach (var node in parsed)
        {
            converter.CopyNode(node, target);
        }
    }

    private static HtmlParseResult ParseText(string text, in HtmlParseOptions options, string encoding, EncodingConfidence confidence)
    {
        var errors = new List<HtmlParseError>();
        var shadowRoots = new DeclarativeShadowRoots();
        AsDom.IDocument source;
        if (options.CollectErrors)
        {
            // The error list hangs on the parser's event: a parser of its own (html5lib and the parser tests only).
            source = CreateParser(options.ScriptingEnabled, errors, shadowRoots.Created).ParseDocument(text);
        }
        else
        {
            var parsers = t_parsers ??= new ThreadParsers();
            parsers.ShadowRoots = shadowRoots;
            try
            {
                source = parsers.Parser(options.ScriptingEnabled).ParseDocument(text);
            }
            finally
            {
                parsers.ShadowRoots = null;
            }
        }

        using (source)
        {
            shadowRoots.Match(source);
            var document = new Document(options.DocumentUrl)
            {
                CharacterSet = encoding,
                Mode = ToDocumentMode(source),
                ScriptingEnabled = options.ScriptingEnabled,
            };
            new DomConverter(document, shadowRoots, options.ScriptsAlreadyStarted).CopyChildren(source, document);
            return new HtmlParseResult(document, encoding, confidence) { Errors = errors };
        }
    }

    private static HtmlParser CreateParser(bool scripting, List<HtmlParseError>? errors, Action<AsDom.IElement> created)
    {
        var parser = new HtmlParser(new HtmlParserOptions
        {
            IsScripting = scripting,
            IsKeepingSourceReferences = true,
            OnCreated = (element, _) => created(element),
        });
        if (errors is not null)
        {
            parser.Error += (_, e) =>
            {
                if (e is HtmlErrorEvent error)
                {
                    errors.Add(new HtmlParseError(error.Position.Line, error.Position.Column, ErrorCode(error.Code)));
                }
            };
        }

        return parser;
    }

    /// <summary>
    /// The reused parsers of one thread, with scripting and without, and the fragment parser's context elements: one per
    /// tag name and quirks mode, in a small document of each quirks mode, which the fragment parse takes its mode from.
    /// </summary>
    private sealed class ThreadParsers
    {
        // More distinct context elements than a page uses; past it the cache starts again.
        private const int MaxContexts = 256;

        private readonly Dictionary<(AsDom.QuirksMode Mode, string? Namespace, string LocalName), AsDom.IElement> _contexts = [];
        private readonly AsDom.IDocument?[] _scratch = new AsDom.IDocument?[3];
        private HtmlParser? _scripting;
        private HtmlParser? _noScripting;

        /// <summary>The declarative shadow roots of the document parse under way on this thread, null between parses.</summary>
        public DeclarativeShadowRoots? ShadowRoots { get; set; }

        public HtmlParser Parser(bool scripting) => scripting
            ? _scripting ??= CreateParser(true, null, Created)
            : _noScripting ??= CreateParser(false, null, Created);

        public AsDom.IElement Context(HtmlParser parser, Element context)
        {
            var mode = context.NodeDocument.Mode switch
            {
                DocumentMode.Quirks => AsDom.QuirksMode.On,
                DocumentMode.LimitedQuirks => AsDom.QuirksMode.Limited,
                _ => AsDom.QuirksMode.Off,
            };
            var key = (mode, context.IsHtml ? null : context.NamespaceUri ?? string.Empty, context.LocalName);
            if (_contexts.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (_contexts.Count >= MaxContexts)
            {
                _contexts.Clear();
            }

            var scratch = _scratch[mode switch { AsDom.QuirksMode.Off => 0, AsDom.QuirksMode.On => 1, _ => 2 }] ??= Scratch(parser, mode);
            var element = key.Item2 is null ? scratch.CreateElement(key.LocalName) : scratch.CreateElement(key.Item2, key.LocalName);
            _contexts[key] = element;
            return element;
        }

        private static AsDom.IDocument Scratch(HtmlParser parser, AsDom.QuirksMode mode)
        {
            var scratch = parser.ParseDocument(string.Empty);
            if (scratch is IConstructableDocument constructable)
            {
                constructable.QuirksMode = mode;
            }

            return scratch;
        }

        private void Created(AsDom.IElement element) => ShadowRoots?.Created(element);
    }

    private static DocumentMode ToDocumentMode(AsDom.IDocument source) =>
        (source as IConstructableDocument)?.QuirksMode switch
        {
            AsDom.QuirksMode.On => DocumentMode.Quirks,
            AsDom.QuirksMode.Limited => DocumentMode.LimitedQuirks,
            _ => DocumentMode.NoQuirks,
        };

    // AngleSharp reports its own error enum, not the WHATWG codes; its member name in kebab case is the code
    // (e.g. "eof", "tag-closed-wrong"). A WHATWG mapping comes with a parser that reports WHATWG codes.
    internal static string ErrorCode(int code)
    {
        var name = Enum.GetName((global::AngleSharp.Html.Parser.HtmlParseError)code) ?? code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var builder = new System.Text.StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0 && !char.IsUpper(name[i - 1]))
            {
                builder.Append('-');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
