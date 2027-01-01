using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral steps of the CSSOM bindings (#1452, #1576): the sheets of a document or shadow tree, the parts of a
/// rule's prelude the rule interfaces show (container, @import, @namespace, @layer, keyframe keys), a MediaList's media and
/// the selector check of insertRule. Both engines call them over the DOM's rule model (<see cref="CssStyleSheet"/>).
/// </summary>
public static class CssomRules
{
    /// <summary>The CSSRule type constants (CSSOM 6.4.2 and the specifications that add rules).</summary>
    public static IReadOnlyList<(string Name, int Value)> RuleTypes { get; } =
    [
        ("STYLE_RULE", 1), ("CHARSET_RULE", 2), ("IMPORT_RULE", 3), ("MEDIA_RULE", 4), ("FONT_FACE_RULE", 5), ("PAGE_RULE", 6),
        ("KEYFRAMES_RULE", 7), ("KEYFRAME_RULE", 8), ("MARGIN_RULE", 9), ("NAMESPACE_RULE", 10), ("COUNTER_STYLE_RULE", 11),
        ("SUPPORTS_RULE", 12), ("FONT_FEATURE_VALUES_RULE", 14),
    ];

    /// <summary>A rule's <c>type</c>: its kind's number, 0 for the kinds without a constant.</summary>
    public static int RuleType(CssRuleModel rule) => (int)rule.Kind < 100 ? (int)rule.Kind : 0;

    /// <summary>The interface of a rule's kind.</summary>
    public static string InterfaceName(CssRuleKind kind) => kind switch
    {
        CssRuleKind.Style => "CSSStyleRule",
        CssRuleKind.Import => "CSSImportRule",
        CssRuleKind.Media => "CSSMediaRule",
        CssRuleKind.FontFace => "CSSFontFaceRule",
        CssRuleKind.Page => "CSSPageRule",
        CssRuleKind.Keyframes => "CSSKeyframesRule",
        CssRuleKind.Keyframe => "CSSKeyframeRule",
        CssRuleKind.Namespace => "CSSNamespaceRule",
        CssRuleKind.Supports => "CSSSupportsRule",
        CssRuleKind.LayerBlock => "CSSLayerBlockRule",
        CssRuleKind.LayerStatement => "CSSLayerStatementRule",
        CssRuleKind.Container => "CSSContainerRule",
        _ => "CSSRule",
    };

    /// <summary>The CSSOM sheets of a document or shadow tree in tree order: its style elements and its loaded style sheet links.</summary>
    public static List<CssStyleSheet> SheetsOf(Node root)
    {
        var sheets = new List<CssStyleSheet>();
        Collect(root);
        return sheets;

        void Collect(Node parent)
        {
            for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is not Element element)
                {
                    continue;
                }

                if (element.IsHtml && element.LocalName == HtmlNames.Style && CssStyleSheet.OfStyleElement(element) is { } own)
                {
                    sheets.Add(own);
                }
                else if (element.IsHtml && element.LocalName == HtmlNames.Link && element.CssSheet is { } linked)
                {
                    sheets.Add(linked);
                }

                Collect(element);
            }
        }
    }

    /// <summary>The adopted sheets of a document or shadow root (CSSOM <c>adoptedStyleSheets</c>).</summary>
    public static IReadOnlyList<CssStyleSheet> AdoptedSheets(Node root) =>
        root is Document document ? document.AdoptedStyleSheets : ((ShadowRoot)root).AdoptedStyleSheets;

    /// <summary>Sets the adopted sheets of a document or shadow root.</summary>
    public static void SetAdoptedSheets(Node root, IReadOnlyList<CssStyleSheet> sheets)
    {
        if (root is Document document)
        {
            document.AdoptedStyleSheets = sheets;
        }
        else
        {
            ((ShadowRoot)root).AdoptedStyleSheets = sheets;
        }
    }

    /// <summary>The script URL of <see cref="AdoptedStyleSheetsSource"/>; never a page position.</summary>
    public const string AdoptedStyleSheetsUrl = "managedwebengine:adopted-style-sheets";

    /// <summary>
    /// <c>adoptedStyleSheets</c> of Document and ShadowRoot as an observable array (WebIDL ObservableArray, #1606): the same
    /// array object per document or shadow root, whose changes (<c>push</c>, an index, <c>length</c>, <c>delete</c>) go through
    /// the engine's own accessor, which checks the sheets and sets them. A function expression each engine evaluates once per
    /// realm with a document, after its own accessors are defined, and calls without arguments.
    /// </summary>
    public const string AdoptedStyleSheetsSource = """
        (function () {
          'use strict';
          const arrays = new WeakMap();
          const isIndex = (key) => typeof key === 'string' && key !== '4294967295' && String(key >>> 0) === key;
          for (const proto of [Document.prototype, ShadowRoot.prototype]) {
            const own = Object.getOwnPropertyDescriptor(proto, 'adoptedStyleSheets');
            Object.defineProperty(proto, 'adoptedStyleSheets', {
              get: { adoptedStyleSheets() {
                const sheets = own.get.call(this);
                let entry = arrays.get(this);
                if (entry === undefined) {
                  const root = this, target = [];
                  const proxy = new Proxy(target, {
                    set(t, key, value) {
                      if (isIndex(key)) {
                        const next = t.slice();
                        next[key] = value;
                        own.set.call(root, next);
                      }
                      const done = Reflect.set(t, key, value);
                      if (key === 'length') own.set.call(root, t.slice());
                      return done;
                    },
                    deleteProperty(t, key) {
                      const done = Reflect.deleteProperty(t, key);
                      own.set.call(root, t.filter(() => true));
                      return done;
                    },
                  });
                  entry = { target, proxy };
                  arrays.set(this, entry);
                }
                entry.target.length = 0;
                entry.target.push(...sheets);
                return entry.proxy;
              } }.adoptedStyleSheets,
              set: { adoptedStyleSheets(value) { own.set.call(this, value); } }.adoptedStyleSheets,
              enumerable: true,
              configurable: true,
            });
          }
        })
        """;

    /// <summary>The sheet of a link element while it is connected.</summary>
    public static CssStyleSheet? LinkSheet(Element link) => link.IsConnected ? link.CssSheet : null;

    /// <summary>A sheet's title: its owner's non-empty title attribute.</summary>
    public static string? Title(CssStyleSheet sheet) =>
        sheet.OwnerNode?.GetAttribute("title") is { Length: > 0 } title ? title : null;

    /// <summary>The media text of a sheet: its owner's media attribute, or a constructed sheet's media.</summary>
    public static string SheetMedia(CssStyleSheet sheet) =>
        sheet.OwnerNode is { } owner ? owner.GetAttribute("media") ?? string.Empty : sheet.ConstructedMedia;

    /// <summary>Writes a sheet's media text: to its owner's media attribute, or a constructed sheet's media.</summary>
    public static void SetSheetMedia(CssStyleSheet sheet, string text)
    {
        if (sheet.OwnerNode is { } owner)
        {
            owner.SetAttribute("media", text);
        }
        else
        {
            sheet.ConstructedMedia = text;
        }
    }

    /// <summary>The media of a MediaList's text, comma-separated.</summary>
    public static IReadOnlyList<string> Media(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The MediaList's text after appendMedium: unchanged when the medium is empty or already there.</summary>
    public static string? AppendMedium(IReadOnlyList<string> media, string medium)
    {
        medium = medium.Trim();
        return medium.Length > 0 && !media.Contains(medium, StringComparer.OrdinalIgnoreCase) ? string.Join(", ", [.. media, medium]) : null;
    }

    /// <summary>The MediaList's text after deleteMedium; a NotFoundError when the medium is not there.</summary>
    public static string DeleteMedium(IReadOnlyList<string> media, string medium)
    {
        medium = medium.Trim();
        if (!media.Contains(medium, StringComparer.OrdinalIgnoreCase))
        {
            throw new DomException("NotFoundError", $"Failed to execute 'deleteMedium' on 'MediaList': Failed to delete '{medium}'.");
        }

        return string.Join(", ", media.Where(m => !m.Equals(medium, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Whether insertRule's text is a style rule whose selector does not parse (a SyntaxError, as in Chrome); the DOM's model
    /// checks the rest (one rule, the index, the hierarchy).
    /// </summary>
    public static bool HasInvalidSelector(string text, CssStyleSheet sheet, Func<string, bool> isValidSelector) =>
        CssRuleModel.ParseOne(text, sheet, null) is { Kind: CssRuleKind.Style } parsed && !isValidSelector(parsed.Prelude);

    /// <summary>The index of the last keyframe with the key, -1 if there is none (CSSKeyframesRule findRule and deleteRule).</summary>
    public static int FindKeyframe(CssRuleModel keyframes, string key)
    {
        var wanted = CssRuleModel.KeyText(key);
        var children = keyframes.Children!;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (children[i].Prelude == wanted)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A @container prelude's name and query.</summary>
    public static (string Name, string Query) ContainerParts(string prelude)
    {
        var paren = prelude.IndexOf('(', StringComparison.Ordinal);
        if (paren <= 0)
        {
            return (string.Empty, prelude);
        }

        var name = prelude[..paren].Trim();
        return name.Contains(' ', StringComparison.Ordinal) || name.Equals("not", StringComparison.OrdinalIgnoreCase)
            ? (string.Empty, prelude)
            : (name, prelude[paren..].Trim());
    }

    /// <summary>An @import prelude's URL, layer and media: <c>url("a.css") layer(x) screen</c>.</summary>
    public static (string Href, string? Layer, string Media) ImportParts(string prelude)
    {
        var rest = prelude.Trim();
        string href;
        if (rest.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            var close = rest.IndexOf(')', StringComparison.Ordinal);
            close = close < 0 ? rest.Length : close;
            href = Unquote(rest[4..close].Trim());
            rest = close < rest.Length ? rest[(close + 1)..].Trim() : string.Empty;
        }
        else
        {
            var end = rest.Length > 0 && rest[0] is '"' or '\'' ? rest.IndexOf(rest[0], 1) : -1;
            end = end < 0 ? rest.Length - 1 : end;
            href = Unquote(rest[..(end + 1)]);
            rest = rest[(end + 1)..].Trim();
        }

        string? layer = null;
        if (rest.StartsWith("layer(", StringComparison.OrdinalIgnoreCase))
        {
            var close = rest.IndexOf(')', StringComparison.Ordinal);
            close = close < 0 ? rest.Length : close;
            layer = rest[6..close].Trim();
            rest = close < rest.Length ? rest[(close + 1)..].Trim() : string.Empty;
        }
        else if (rest.Equals("layer", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("layer ", StringComparison.OrdinalIgnoreCase))
        {
            layer = string.Empty;
            rest = rest[5..].Trim();
        }

        return (href, layer, rest);
    }

    /// <summary>A @namespace rule's prefix, empty without one.</summary>
    public static string NamespacePrefix(string prelude) =>
        prelude.Split(' ', 2) is [var first, _] && !first.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && first[0] is not ('"' or '\'') ? first : string.Empty;

    /// <summary>A @namespace rule's namespace URI.</summary>
    public static string NamespaceUri(string prelude) => Unquote(prelude.Split(' ')[^1]);

    /// <summary>The names of a @layer statement.</summary>
    public static string[] LayerNames(string prelude) => prelude.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The text without its quotes, if it is a quoted string.</summary>
    public static string Unquote(string text) =>
        text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;
}
