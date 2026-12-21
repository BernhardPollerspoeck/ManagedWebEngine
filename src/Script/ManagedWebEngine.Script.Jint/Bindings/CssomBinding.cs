using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The CSSOM core (#1452): StyleSheet and CSSStyleSheet (constructed, and the sheets of style and link elements:
/// <c>style.sheet</c>, <c>link.sheet</c>, <c>document.styleSheets</c>, <c>shadowRoot.styleSheets</c>), StyleSheetList,
/// CSSRuleList, MediaList and the rule interfaces, over the DOM's mutable rule model (<see cref="CssStyleSheet"/>); a change
/// marks the sheet's scope dirty and Core parses its text again before the next style update. <c>document.domain</c> too.
/// </summary>
internal sealed partial class DomBindings
{
    private void DefineCssom()
    {
        var styleSheetBase = Interface("StyleSheet", null);
        Accessor(styleSheetBase, "type", _ => "text/css");
        Accessor(styleSheetBase, "href", t => Str(ThisSheet(t).Href));
        Accessor(styleSheetBase, "ownerNode", t => Wrap(ThisSheet(t).OwnerNode));
        Accessor(styleSheetBase, "parentStyleSheet", _ => JsValue.Null);
        Accessor(styleSheetBase, "title", t => Str(ThisSheet(t).OwnerNode?.GetAttribute("title") is { Length: > 0 } title ? title : null));
        Accessor(styleSheetBase, "media", t =>
        {
            var wrapper = (StyleSheetWrapper)t;
            ThisSheet(t);
            var sheet = wrapper.Sheet;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"],
                () => sheet.OwnerNode is { } owner ? owner.GetAttribute("media") ?? string.Empty : sheet.ConstructedMedia,
                text =>
                {
                    if (sheet.OwnerNode is { } owner)
                    {
                        owner.SetAttribute("media", text);
                    }
                    else
                    {
                        sheet.ConstructedMedia = text;
                    }
                });
        }, (t, value) => ((MediaListWrapper)((ObjectInstance)t).Get("media")).Write(NullToEmpty(value)));
        Accessor(styleSheetBase, "disabled", t => ThisSheet(t).Disabled, (t, value) => ThisSheet(t).Disabled = TypeConverter.ToBoolean(value));

        var styleSheet = Interface("CSSStyleSheet", "StyleSheet", (prototype, args) =>
        {
            var sheet = new CssStyleSheet();
            if (args.Length > 0 && args[0] is ObjectInstance options)
            {
                if (options.Get("media") is { } media && !media.IsUndefined())
                {
                    sheet.ConstructedMedia = media is ObjectInstance list && list.Get("mediaText") is JsString text
                        ? text.ToString()
                        : TypeConverter.ToString(media);
                }

                sheet.Disabled = TypeConverter.ToBoolean(options.Get("disabled"));
            }

            return new StyleSheetWrapper(this, sheet, prototype);
        });
        Accessor(styleSheet, "ownerRule", _ => JsValue.Null);
        Accessor(styleSheet, "cssRules", t => RuleList(ReadableSheet(t, "cssRules")));
        Accessor(styleSheet, "rules", t => RuleList(ReadableSheet(t, "rules")));
        Method(styleSheet, "insertRule", 1, (t, args) =>
        {
            var sheet = ReadableSheet(t, "insertRule");
            var rule = Text(args, 0, "insertRule");
            return sheet.InsertRule(CheckedRule(rule, sheet, "insertRule"), args.Length > 1 ? (int)TypeConverter.ToUint32(args[1]) : 0);
        });
        Method(styleSheet, "deleteRule", 1, (t, args) =>
        {
            ReadableSheet(t, "deleteRule").DeleteRule((int)TypeConverter.ToUint32(args.Length > 0 ? args[0] : throw TypeError(
                "Failed to execute 'deleteRule' on 'CSSStyleSheet': 1 argument required, but only 0 present.")));
            return JsValue.Undefined;
        });
        Method(styleSheet, "addRule", 0, (t, args) =>
        {
            // The legacy addRule (CSSOM): "selector { block }" inserted at the index, at the end by default; returns -1.
            var sheet = ReadableSheet(t, "addRule");
            var selector = args.Length > 0 ? TypeConverter.ToString(args[0]) : "undefined";
            var block = args.Length > 1 ? TypeConverter.ToString(args[1]) : "undefined";
            var index = args.Length > 2 && !args[2].IsUndefined() ? (int)TypeConverter.ToUint32(args[2]) : sheet.Rules.Count;
            var text = selector + " { " + block + " }";
            sheet.InsertRule(CheckedRule(text, sheet, "addRule"), index);
            return -1;
        });
        Method(styleSheet, "removeRule", 0, (t, args) =>
        {
            ReadableSheet(t, "removeRule").DeleteRule(args.Length > 0 ? (int)TypeConverter.ToUint32(args[0]) : 0);
            return JsValue.Undefined;
        });
        Method(styleSheet, "replaceSync", 1, (t, args) =>
        {
            ConstructedSheet(t, "replaceSync").Text = Text(args, 0, "replaceSync");
            return JsValue.Undefined;
        });
        Method(styleSheet, "replace", 1, (t, args) =>
        {
            var promise = (ObjectInstance)Engine.GetValue("Promise");
            try
            {
                ConstructedSheet(t, "replace").Text = Text(args, 0, "replace");
            }
            catch (JavaScriptException exception)
            {
                return Engine.Call(promise.Get("reject"), promise, [exception.Error]);
            }

            return Engine.Call(promise.Get("resolve"), promise, [t]);
        });

        var sheetList = Interface("StyleSheetList", null);
        Accessor(sheetList, "length", t => This<SheetListWrapper>(t, "StyleSheetList").Length);
        Method(sheetList, "item", 1, (t, args) => This<SheetListWrapper>(t, "StyleSheetList").Item(Index(args)) ?? JsValue.Null);
        CopyArrayIteration(sheetList, withForEach: false);

        var ruleList = Interface("CSSRuleList", null);
        Accessor(ruleList, "length", t => This<RuleListWrapper>(t, "CSSRuleList").Length);
        Method(ruleList, "item", 1, (t, args) => This<RuleListWrapper>(t, "CSSRuleList").Item(Index(args)) ?? JsValue.Null);
        CopyArrayIteration(ruleList, withForEach: false);

        var mediaList = Interface("MediaList", null);
        Accessor(mediaList, "mediaText", t => This<MediaListWrapper>(t, "MediaList").Text,
            (t, value) => This<MediaListWrapper>(t, "MediaList").Write(NullToEmpty(value)));
        Accessor(mediaList, "length", t => This<MediaListWrapper>(t, "MediaList").Length);
        Method(mediaList, "item", 1, (t, args) => This<MediaListWrapper>(t, "MediaList").Item(Index(args)) ?? JsValue.Null);
        Method(mediaList, "toString", 0, (t, _) => This<MediaListWrapper>(t, "MediaList").Text);
        Method(mediaList, "appendMedium", 1, (t, args) =>
        {
            var list = This<MediaListWrapper>(t, "MediaList");
            var medium = Text(args, 0, "appendMedium").Trim();
            if (medium.Length > 0 && !list.Media.Contains(medium, StringComparer.OrdinalIgnoreCase))
            {
                list.Write(string.Join(", ", [.. list.Media, medium]));
            }

            return JsValue.Undefined;
        });
        Method(mediaList, "deleteMedium", 1, (t, args) =>
        {
            var list = This<MediaListWrapper>(t, "MediaList");
            var medium = Text(args, 0, "deleteMedium").Trim();
            if (!list.Media.Contains(medium, StringComparer.OrdinalIgnoreCase))
            {
                throw DomError("NotFoundError", $"Failed to execute 'deleteMedium' on 'MediaList': Failed to delete '{medium}'.");
            }

            list.Write(string.Join(", ", list.Media.Where(m => !m.Equals(medium, StringComparison.OrdinalIgnoreCase))));
            return JsValue.Undefined;
        });
        CopyArrayIteration(mediaList, withForEach: false);

        // The rule interfaces (CSSOM 6.4, CSS Conditional 3/5, CSS Cascade 5, CSS Animations 1, CSS Fonts 4).
        var rule = Interface("CSSRule", null);
        foreach (var (name, value) in new[] { ("STYLE_RULE", 1), ("CHARSET_RULE", 2), ("IMPORT_RULE", 3), ("MEDIA_RULE", 4),
            ("FONT_FACE_RULE", 5), ("PAGE_RULE", 6), ("KEYFRAMES_RULE", 7), ("KEYFRAME_RULE", 8), ("MARGIN_RULE", 9),
            ("NAMESPACE_RULE", 10), ("COUNTER_STYLE_RULE", 11), ("SUPPORTS_RULE", 12), ("FONT_FEATURE_VALUES_RULE", 14) })
        {
            Constant(rule, name, value);
            Constant((ObjectInstance)Engine.GetValue("CSSRule"), name, value);
        }

        Accessor(rule, "type", t => (int)ThisRule(t).Kind < 100 ? (int)ThisRule(t).Kind : 0);
        Accessor(rule, "cssText", t => RuleText(ThisRule(t), string.Empty), (_, _) => { });
        Accessor(rule, "parentRule", t => ThisRule(t).ParentRule is { } parent ? RuleWrapper(parent) : JsValue.Null);
        Accessor(rule, "parentStyleSheet", t => SheetWrapper(ThisRule(t).ParentStyleSheet));

        var grouping = Interface("CSSGroupingRule", "CSSRule");
        Accessor(grouping, "cssRules", t => RuleList(ThisRule(t)));
        Method(grouping, "insertRule", 1, (t, args) =>
        {
            var target = ThisRule(t);
            var text = Text(args, 0, "insertRule");
            return target.InsertRule(CheckedRule(text, target.ParentStyleSheet, "insertRule"), args.Length > 1 ? (int)TypeConverter.ToUint32(args[1]) : 0);
        });
        Method(grouping, "deleteRule", 1, (t, args) =>
        {
            ThisRule(t).DeleteRule((int)TypeConverter.ToUint32(args.Length > 0 ? args[0] : throw TypeError(
                "Failed to execute 'deleteRule' on 'CSSGroupingRule': 1 argument required, but only 0 present.")));
            return JsValue.Undefined;
        });
        var condition = Interface("CSSConditionRule", "CSSGroupingRule");
        Accessor(condition, "conditionText", t => ThisRule(t).Prelude);

        var media = Interface("CSSMediaRule", "CSSConditionRule");
        Accessor(media, "media", t =>
        {
            var target = ThisRule(t);
            var wrapper = (RuleWrapperObject)t;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"], () => target.Prelude, text => target.Prelude = text);
        });
        Interface("CSSSupportsRule", "CSSConditionRule");
        var container = Interface("CSSContainerRule", "CSSConditionRule");
        Accessor(container, "containerName", t => ContainerParts(ThisRule(t).Prelude).Name);
        Accessor(container, "containerQuery", t => ContainerParts(ThisRule(t).Prelude).Query);
        var layerBlock = Interface("CSSLayerBlockRule", "CSSGroupingRule");
        Accessor(layerBlock, "name", t => ThisRule(t).Prelude);
        var layerStatement = Interface("CSSLayerStatementRule", "CSSRule");
        Accessor(layerStatement, "nameList", t => Engine.Intrinsics.Array.ConstructFast(ThisRule(t).Prelude
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(n => (JsValue)n).ToArray()));

        var style = Interface("CSSStyleRule", "CSSRule");
        Accessor(style, "selectorText", t => ThisRule(t).Prelude, (t, value) =>
        {
            var text = TypeConverter.ToString(value);
            if (Host.IsValidSelector(text))
            {
                ThisRule(t).Prelude = text;
            }
        });
        Accessor(style, "style", t => RuleStyle(t));
        Accessor(style, "styleMap", _ => JsValue.Undefined);

        var page = Interface("CSSPageRule", "CSSGroupingRule");
        Accessor(page, "selectorText", t => ThisRule(t).Prelude, (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
        Accessor(page, "style", t => RuleStyle(t));

        var fontFace = Interface("CSSFontFaceRule", "CSSRule");
        Accessor(fontFace, "style", t => RuleStyle(t));

        var import = Interface("CSSImportRule", "CSSRule");
        Accessor(import, "href", t => ImportParts(ThisRule(t).Prelude).Href);
        Accessor(import, "media", t =>
        {
            var target = ThisRule(t);
            var wrapper = (RuleWrapperObject)t;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"], () => ImportParts(target.Prelude).Media, _ => { });
        });
        Accessor(import, "layerName", t => Str(ImportParts(ThisRule(t).Prelude).Layer));
        Accessor(import, "supportsText", _ => JsValue.Null);
        Accessor(import, "styleSheet", _ => JsValue.Null);

        var nameSpace = Interface("CSSNamespaceRule", "CSSRule");
        Accessor(nameSpace, "prefix", t => ThisRule(t).Prelude.Split(' ', 2) is [var first, _] && !first.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && first[0] is not ('"' or '\'') ? first : string.Empty);
        Accessor(nameSpace, "namespaceURI", t => Unquote(ThisRule(t).Prelude.Split(' ')[^1]));

        var keyframes = Interface("CSSKeyframesRule", "CSSRule");
        Accessor(keyframes, "name", t => Unquote(ThisRule(t).Prelude), (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
        Accessor(keyframes, "cssRules", t => RuleList(ThisRule(t)));
        Accessor(keyframes, "length", t => ThisRule(t).Children!.Count);
        Method(keyframes, "appendRule", 1, (t, args) =>
        {
            ThisRule(t).AppendKeyframe(Text(args, 0, "appendRule"));
            return JsValue.Undefined;
        });
        Method(keyframes, "deleteRule", 1, (t, args) =>
        {
            var target = ThisRule(t);
            var index = FindKeyframe(target, Text(args, 0, "deleteRule"));
            if (index >= 0)
            {
                target.DeleteRule(index);
            }

            return JsValue.Undefined;
        });
        Method(keyframes, "findRule", 1, (t, args) =>
        {
            var target = ThisRule(t);
            var index = FindKeyframe(target, Text(args, 0, "findRule"));
            return index >= 0 ? RuleWrapper(target.Children![index]) : JsValue.Null;
        });
        var keyframe = Interface("CSSKeyframeRule", "CSSRule");
        Accessor(keyframe, "keyText", t => ThisRule(t).Prelude, (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
        Accessor(keyframe, "style", t => RuleStyle(t));

        // The sheets of style and link elements, of the document and of shadow roots.
        Accessor(_prototypes["HTMLStyleElement"], "sheet", t => SheetWrapper(CssStyleSheet.OfStyleElement(This<Element>(t))));
        Accessor(_prototypes["HTMLLinkElement"], "sheet", t =>
        {
            var link = This<Element>(t);
            return SheetWrapper(link.IsConnected ? link.CssSheet : null);
        });
        Accessor(_prototypes["Document"], "styleSheets", t => StyleSheets(ThisWrapper(t), This<Document>(t)));
        Accessor(_prototypes["ShadowRoot"], "styleSheets", t => StyleSheets(ThisWrapper(t), This<ShadowRoot>(t)));
        Accessor(_prototypes["Document"], "domain", t => This<Document>(t).Origin is { IsOpaque: false } origin ? origin.Host : string.Empty,
            (t, value) => Host.SetDocumentDomain(This<Document>(t), TypeConverter.ToString(value)));
    }

    private JsValue StyleSheets(NodeWrapper wrapper, Node root) =>
        wrapper.StyleSheets ??= new SheetListWrapper(this, _prototypes["StyleSheetList"], () => SheetsOf(root));

    /// <summary>The CSSOM sheets of a document or shadow tree in tree order: its style elements and its loaded style sheet links.</summary>
    private static List<CssStyleSheet> SheetsOf(Node root)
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

    /// <summary>The script object of a rule (for the rule lists).</summary>
    public JsValue WrapRule(CssRuleModel rule) => RuleWrapper(rule);

    /// <summary>The script object of a sheet (for the sheet lists).</summary>
    public JsValue WrapSheet(CssStyleSheet sheet) => SheetWrapper(sheet);

    private JsValue SheetWrapper(CssStyleSheet? sheet) =>
        sheet is null ? JsValue.Null : sheet.ScriptWrapper as StyleSheetWrapper ?? new StyleSheetWrapper(this, sheet, _prototypes["CSSStyleSheet"]);

    private JsValue RuleWrapper(CssRuleModel rule) =>
        rule.ScriptWrapper as RuleWrapperObject ?? new RuleWrapperObject(this, rule, _prototypes[rule.Kind switch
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
        }]);

    private RuleListWrapper RuleList(CssStyleSheet sheet) =>
        sheet.ScriptWrapper is StyleSheetWrapper wrapper
            ? wrapper.Rules ??= new RuleListWrapper(this, _prototypes["CSSRuleList"], () => sheet.Rules)
            : new RuleListWrapper(this, _prototypes["CSSRuleList"], () => sheet.Rules);

    private RuleListWrapper RuleList(CssRuleModel rule) =>
        ((RuleWrapperObject)RuleWrapper(rule)).Rules ??= new RuleListWrapper(this, _prototypes["CSSRuleList"], () => rule.Children ?? []);

    private StyleDeclarationWrapper RuleStyle(JsValue thisObject)
    {
        var rule = ThisRule(thisObject);
        var wrapper = (RuleWrapperObject)thisObject;
        return wrapper.Style ??= new StyleDeclarationWrapper(this, _prototypes["CSSStyleDeclaration"], () => rule.Body, text => rule.Body = text)
        {
            ParentRule = wrapper,
        };
    }

    /// <summary>
    /// The rule text of insertRule, checked for what only the parser knows: a style rule's selector must parse (else a
    /// SyntaxError, as in Chrome); the DOM's model checks the rest (one rule, the index, the hierarchy).
    /// </summary>
    private string CheckedRule(string text, CssStyleSheet sheet, string method)
    {
        if (CssRuleModel.ParseOne(text, sheet, null) is { Kind: CssRuleKind.Style } parsed && !Host.IsValidSelector(parsed.Prelude))
        {
            throw DomError("SyntaxError", $"Failed to execute '{method}' on 'CSSStyleSheet': Failed to parse the rule '{text}'.");
        }

        return text;
    }

    /// <summary>A rule's cssText as Chrome writes it: declarations as the cascade parses them, children indented.</summary>
    private string RuleText(CssRuleModel rule, string indent)
    {
        string Declarations(string body) => StyleDeclarationWrapper.Serialize(body.Length == 0 ? [] : Host.ParseStyleDeclarations(body));
        string Block(string head, string body) => body.Length == 0 ? head + " { }" : head + " { " + body + " }";
        switch (rule.Kind)
        {
            case CssRuleKind.Style or CssRuleKind.Keyframe:
                return Block(rule.Prelude, Declarations(rule.Body));
            case CssRuleKind.Media or CssRuleKind.Supports or CssRuleKind.Container or CssRuleKind.LayerBlock or CssRuleKind.Keyframes:
            {
                var head = ("@" + rule.AtName + " " + rule.Prelude).TrimEnd();
                var builder = new StringBuilder(head).Append(" {");
                foreach (var child in rule.Children!)
                {
                    builder.Append('\n').Append(indent).Append("  ").Append(RuleText(child, indent + "  "));
                }

                return builder.Append('\n').Append(indent).Append('}').ToString();
            }

            default:
                return rule.CssText;
        }
    }

    private CssStyleSheet ThisSheet(JsValue thisObject) =>
        thisObject is StyleSheetWrapper wrapper && wrapper.Bindings == this ? wrapper.Sheet : throw TypeError("Illegal invocation");

    /// <summary>The sheet, if scripts may read its rules (CSSOM: a SecurityError for a sheet that is not origin-clean).</summary>
    private CssStyleSheet ReadableSheet(JsValue thisObject, string member)
    {
        var sheet = ThisSheet(thisObject);
        return sheet.OriginClean
            ? sheet
            : throw DomError("SecurityError", member is "cssRules" or "rules"
                ? $"Failed to read the '{member}' property from 'CSSStyleSheet': Cannot access rules"
                : $"Failed to execute '{member}' on 'CSSStyleSheet': Cannot access StyleSheet to {member}");
    }

    private CssStyleSheet ConstructedSheet(JsValue thisObject, string method)
    {
        var sheet = ThisSheet(thisObject);
        return sheet.IsConstructed
            ? sheet
            : throw DomError("NotAllowedError", $"Failed to execute '{method}' on 'CSSStyleSheet': Can't call {method} on non-constructed CSSStyleSheets.");
    }

    private CssRuleModel ThisRule(JsValue thisObject) =>
        thisObject is RuleWrapperObject wrapper && wrapper.Bindings == this ? wrapper.Rule : throw TypeError("Illegal invocation");

    private static int FindKeyframe(CssRuleModel keyframes, string key)
    {
        static string Normalize(string text) => string.Join(",", text.Split(',', StringSplitOptions.TrimEntries)
            .Select(part => part.ToLowerInvariant() switch { "from" => "0%", "to" => "100%", var other => other }));

        var wanted = Normalize(key);
        var children = keyframes.Children!;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (Normalize(children[i].Prelude) == wanted)
            {
                return i;
            }
        }

        return -1;
    }

    private static (string Name, string Query) ContainerParts(string prelude)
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
    private static (string Href, string? Layer, string Media) ImportParts(string prelude)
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

    private static string Unquote(string text) =>
        text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;
}

/// <summary>The script object of a CSS style sheet (CSSStyleSheet).</summary>
internal sealed class StyleSheetWrapper : ObjectInstance
{
    public StyleSheetWrapper(DomBindings bindings, CssStyleSheet sheet, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Sheet = sheet;
        Prototype = prototype;
        sheet.ScriptWrapper = this;
    }

    public DomBindings Bindings { get; }

    public CssStyleSheet Sheet { get; }

    public RuleListWrapper? Rules { get; set; }

    public MediaListWrapper? Media { get; set; }
}

/// <summary>The script object of a CSS rule; its prototype is the interface of the rule's kind.</summary>
internal sealed class RuleWrapperObject : ObjectInstance
{
    public RuleWrapperObject(DomBindings bindings, CssRuleModel rule, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Rule = rule;
        Prototype = prototype;
        rule.ScriptWrapper = this;
    }

    public DomBindings Bindings { get; }

    public CssRuleModel Rule { get; }

    public RuleListWrapper? Rules { get; set; }

    public StyleDeclarationWrapper? Style { get; set; }

    public MediaListWrapper? Media { get; set; }
}

/// <summary>A live CSSRuleList over a sheet's or a rule's rules.</summary>
internal sealed class RuleListWrapper(DomBindings bindings, ObjectInstance prototype, Func<IReadOnlyList<CssRuleModel>> rules)
    : ListWrapper(bindings, prototype)
{
    public override int Length => rules().Count;

    public override JsValue? Item(int index)
    {
        var list = rules();
        return index >= 0 && index < list.Count ? Bindings.WrapRule(list[index]) : null;
    }
}

/// <summary>A live StyleSheetList of a document or shadow root.</summary>
internal sealed class SheetListWrapper(DomBindings bindings, ObjectInstance prototype, Func<List<CssStyleSheet>> sheets)
    : ListWrapper(bindings, prototype)
{
    public override int Length => sheets().Count;

    public override JsValue? Item(int index)
    {
        var list = sheets();
        return index >= 0 && index < list.Count ? Bindings.WrapSheet(list[index]) : null;
    }
}

/// <summary>A MediaList over a text it reads and writes (a media attribute, a constructed sheet's media, a media rule's prelude).</summary>
internal sealed class MediaListWrapper(DomBindings bindings, ObjectInstance prototype, Func<string> read, Action<string> write)
    : ListWrapper(bindings, prototype)
{
    public string Text => string.Join(", ", Media);

    public IReadOnlyList<string> Media => read().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public void Write(string text) => write(text);

    public override int Length => Media.Count;

    public override JsValue? Item(int index)
    {
        var media = Media;
        return index >= 0 && index < media.Count ? new JsString(media[index]) : null;
    }
}
