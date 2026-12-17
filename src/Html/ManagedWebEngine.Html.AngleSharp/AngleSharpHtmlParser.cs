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
    public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
    {
        var sniffed = EncodingSniffer.Sniff(bytes, options.TransportEncoding);
        var text = sniffed.Encoding.GetString(bytes[sniffed.BomLength..]);

        var errors = new List<HtmlParseError>();
        var shadowRoots = new DeclarativeShadowRoots();
        var parser = CreateParser(options, options.CollectErrors ? errors : null, shadowRoots);
        using var source = parser.ParseDocument(text);
        shadowRoots.Match(source);

        var document = new Document(options.DocumentUrl)
        {
            CharacterSet = sniffed.Name,
            Mode = ToDocumentMode(source),
            ScriptingEnabled = options.ScriptingEnabled,
        };
        DomConverter.CopyChildren(source, document, shadowRoots);

        return new HtmlParseResult(document, sniffed.Name, sniffed.Confidence) { Errors = errors };
    }

    public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(markup);
        ArgumentNullException.ThrowIfNull(context);

        var parser = CreateParser(options, null, null);
        using var scratch = parser.ParseDocument(string.Empty);
        if (scratch is IConstructableDocument constructable)
        {
            constructable.QuirksMode = context.NodeDocument.Mode switch
            {
                DocumentMode.Quirks => AsDom.QuirksMode.On,
                DocumentMode.LimitedQuirks => AsDom.QuirksMode.Limited,
                _ => AsDom.QuirksMode.Off,
            };
        }

        var asContext = context.IsHtml
            ? scratch.CreateElement(context.LocalName)
            : scratch.CreateElement(context.NamespaceUri ?? string.Empty, context.LocalName);
        var parsed = parser.ParseFragment(markup, asContext);

        var document = context.NodeDocument;
        var holder = document.CreateDocumentFragment();
        var shadowRoots = new DeclarativeShadowRoots { FromTemplates = options.AllowDeclarativeShadowRoots };
        foreach (var node in parsed)
        {
            DomConverter.CopyNode(node, holder, document, shadowRoots);
        }

        var result = new List<Node>(holder.ChildNodes.Count);
        while (holder.FirstChild is { } first)
        {
            result.Add(holder.RemoveChild(first));
        }

        return result;
    }

    private static HtmlParser CreateParser(in HtmlParseOptions options, List<HtmlParseError>? errors, DeclarativeShadowRoots? shadowRoots)
    {
        var parser = new HtmlParser(new HtmlParserOptions
        {
            IsScripting = options.ScriptingEnabled,
            IsKeepingSourceReferences = true,
            OnCreated = shadowRoots is null ? null : (element, _) => shadowRoots.Created(element),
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
