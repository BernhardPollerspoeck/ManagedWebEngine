using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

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
        Accessor(styleSheetBase, "title", t => Str(CssomRules.Title(ThisSheet(t))));
        Accessor(styleSheetBase, "media", t =>
        {
            var sheet = ThisSheet(t);
            var wrapper = (StyleSheetWrapper)t;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"],
                () => CssomRules.SheetMedia(sheet), text => CssomRules.SetSheetMedia(sheet, text));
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
            if (CssomRules.AppendMedium(list.Media, Text(args, 0, "appendMedium")) is { } text)
            {
                list.Write(text);
            }

            return JsValue.Undefined;
        });
        Method(mediaList, "deleteMedium", 1, (t, args) =>
        {
            var list = This<MediaListWrapper>(t, "MediaList");
            list.Write(CssomRules.DeleteMedium(list.Media, Text(args, 0, "deleteMedium")));
            return JsValue.Undefined;
        });
        CopyArrayIteration(mediaList, withForEach: false);

        // The rule interfaces (CSSOM 6.4, CSS Conditional 3/5, CSS Cascade 5, CSS Animations 1, CSS Fonts 4).
        var rule = Interface("CSSRule", null);
        foreach (var (name, value) in CssomRules.RuleTypes)
        {
            Constant(rule, name, value);
            Constant((ObjectInstance)Engine.GetValue("CSSRule"), name, value);
        }

        Accessor(rule, "type", t => CssomRules.RuleType(ThisRule(t)));
        Accessor(rule, "cssText", t => RuleText(ThisRule(t)), (_, _) => { });
        Accessor(rule, "parentRule", t => ThisRule(t).ParentRule is { } parent ? WrapRule(parent) : JsValue.Null);
        Accessor(rule, "parentStyleSheet", t => WrapSheet(ThisRule(t).ParentStyleSheet));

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
            var wrapper = (CssRuleWrapper)t;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"], () => target.Prelude, text => target.Prelude = text);
        });
        Interface("CSSSupportsRule", "CSSConditionRule");
        var container = Interface("CSSContainerRule", "CSSConditionRule");
        Accessor(container, "containerName", t => CssomRules.ContainerParts(ThisRule(t).Prelude).Name);
        Accessor(container, "containerQuery", t => CssomRules.ContainerParts(ThisRule(t).Prelude).Query);
        var layerBlock = Interface("CSSLayerBlockRule", "CSSGroupingRule");
        Accessor(layerBlock, "name", t => ThisRule(t).Prelude);
        var layerStatement = Interface("CSSLayerStatementRule", "CSSRule");
        Accessor(layerStatement, "nameList", t => Engine.Intrinsics.Array.ConstructFast(CssomRules.LayerNames(ThisRule(t).Prelude)
            .Select(n => (JsValue)n).ToArray()));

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

        var page = Interface("CSSPageRule", "CSSGroupingRule");
        Accessor(page, "selectorText", t => ThisRule(t).Prelude, (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
        Accessor(page, "style", t => RuleStyle(t));

        var fontFace = Interface("CSSFontFaceRule", "CSSRule");
        Accessor(fontFace, "style", t => RuleStyle(t));

        var import = Interface("CSSImportRule", "CSSRule");
        Accessor(import, "href", t => CssomRules.ImportParts(ThisRule(t).Prelude).Href);
        Accessor(import, "media", t =>
        {
            var target = ThisRule(t);
            var wrapper = (CssRuleWrapper)t;
            return wrapper.Media ??= new MediaListWrapper(this, _prototypes["MediaList"], () => CssomRules.ImportParts(target.Prelude).Media, _ => { });
        });
        Accessor(import, "layerName", t => Str(CssomRules.ImportParts(ThisRule(t).Prelude).Layer));
        Accessor(import, "supportsText", _ => JsValue.Null);
        Accessor(import, "styleSheet", _ => JsValue.Null);

        var nameSpace = Interface("CSSNamespaceRule", "CSSRule");
        Accessor(nameSpace, "prefix", t => CssomRules.NamespacePrefix(ThisRule(t).Prelude));
        Accessor(nameSpace, "namespaceURI", t => CssomRules.NamespaceUri(ThisRule(t).Prelude));

        var keyframes = Interface("CSSKeyframesRule", "CSSRule");
        Accessor(keyframes, "name", t => CssomRules.Unquote(ThisRule(t).Prelude), (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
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
            var index = CssomRules.FindKeyframe(target, Text(args, 0, "deleteRule"));
            if (index >= 0)
            {
                target.DeleteRule(index);
            }

            return JsValue.Undefined;
        });
        Method(keyframes, "findRule", 1, (t, args) =>
        {
            var target = ThisRule(t);
            var index = CssomRules.FindKeyframe(target, Text(args, 0, "findRule"));
            return index >= 0 ? WrapRule(target.Children![index]) : JsValue.Null;
        });
        var keyframe = Interface("CSSKeyframeRule", "CSSRule");
        Accessor(keyframe, "keyText", t => ThisRule(t).Prelude, (t, value) => ThisRule(t).Prelude = TypeConverter.ToString(value));
        Accessor(keyframe, "style", t => RuleStyle(t));

        // The sheets of style and link elements, of the document and of shadow roots.
        Accessor(_prototypes["HTMLStyleElement"], "sheet", t => WrapSheet(CssStyleSheet.OfStyleElement(This<Element>(t))));
        Accessor(_prototypes["HTMLLinkElement"], "sheet", t =>
        {
            var link = This<Element>(t);
            return WrapSheet(CssomRules.LinkSheet(link));
        });
        Accessor(_prototypes["Document"], "styleSheets", t => StyleSheets(ThisWrapper(t), This<Document>(t)));
        Accessor(_prototypes["ShadowRoot"], "styleSheets", t => StyleSheets(ThisWrapper(t), This<ShadowRoot>(t)));
        AdoptedStyleSheets("Document", t => This<Document>(t));
        AdoptedStyleSheets("ShadowRoot", t => This<ShadowRoot>(t));
        Accessor(_prototypes["Document"], "domain", t => This<Document>(t).Origin is { IsOpaque: false } origin ? origin.Host : string.Empty,
            (t, value) => Host.SetDocumentDomain(This<Document>(t), TypeConverter.ToString(value)));
    }

    // Parsed once per process: every realm with a document evaluates the same script (#1606).
    private static readonly Prepared<Acornima.Ast.Script> AdoptedStyleSheetsPrepared =
        Engine.PrepareScript(AdoptedStyleSheetsScript.Source, AdoptedStyleSheetsScript.SourceUrl);

    /// <summary>Makes adoptedStyleSheets an observable array (#1606), over the accessors; once the realm's globals are set up.</summary>
    internal void MakeAdoptedStyleSheetsObservable() => Engine.Call(Engine.Evaluate(AdoptedStyleSheetsPrepared));

    // adoptedStyleSheets of Document and ShadowRoot: a new array of the sheets, and the setter that checks and sets them;
    // AdoptedStyleSheetsScript makes them an observable array (#1606).
    private void AdoptedStyleSheets(string interfaceName, Func<JsValue, Node> root)
    {
        Accessor(_prototypes[interfaceName], "adoptedStyleSheets", t =>
            Engine.Intrinsics.Array.ConstructFast(CssomRules.AdoptedSheets(root(t)).Select(sheet => WrapSheet(sheet)).ToArray()),
            (t, value) =>
            {
                var target = root(t);
                if (value is not ObjectInstance list)
                {
                    throw TypeError($"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}': The provided value cannot be converted to a sequence.");
                }

                var sheets = new List<CssStyleSheet>();
                var length = (int)TypeConverter.ToLength(list.Get("length"));
                for (var i = 0; i < length; i++)
                {
                    sheets.Add(list.Get(i) is StyleSheetWrapper wrapper && wrapper.Bindings == this
                        ? wrapper.Sheet.IsConstructed
                            ? wrapper.Sheet
                            : throw DomError("NotAllowedError", $"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}': Can't adopt non-constructed stylesheets.")
                        : throw TypeError($"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}': Failed to convert value to 'CSSStyleSheet'."));
                }

                CssomRules.SetAdoptedSheets(target, sheets);
            });
    }

    private JsValue StyleSheets(NodeWrapper wrapper, Node root) =>
        wrapper.StyleSheets ??= new SheetListWrapper(this, _prototypes["StyleSheetList"], () => CssomRules.SheetsOf(root));

    /// <summary>The script object of a sheet, made on first use; null for no sheet.</summary>
    public JsValue WrapSheet(CssStyleSheet? sheet) =>
        sheet is null ? JsValue.Null : sheet.ScriptWrapper as StyleSheetWrapper ?? new StyleSheetWrapper(this, sheet, _prototypes["CSSStyleSheet"]);

    /// <summary>The script object of a rule, made on first use, with the prototype of its kind's interface.</summary>
    public JsValue WrapRule(CssRuleModel rule) =>
        rule.ScriptWrapper as CssRuleWrapper ?? new CssRuleWrapper(this, rule, _prototypes[CssomRules.InterfaceName(rule.Kind)]);

    private RuleListWrapper RuleList(CssStyleSheet sheet) =>
        sheet.ScriptWrapper is StyleSheetWrapper wrapper
            ? wrapper.Rules ??= new RuleListWrapper(this, _prototypes["CSSRuleList"], () => sheet.Rules)
            : new RuleListWrapper(this, _prototypes["CSSRuleList"], () => sheet.Rules);

    private RuleListWrapper RuleList(CssRuleModel rule) =>
        ((CssRuleWrapper)WrapRule(rule)).Rules ??= new RuleListWrapper(this, _prototypes["CSSRuleList"], () => rule.Children ?? []);

    private StyleDeclarationWrapper RuleStyle(JsValue thisObject)
    {
        var rule = ThisRule(thisObject);
        var wrapper = (CssRuleWrapper)thisObject;
        return wrapper.Style ??= new StyleDeclarationWrapper(this, _prototypes["CSSStyleDeclaration"],
            new StyleDeclarationBlock(() => rule.Declarations, rule.SetDeclarations, ParseCss, CssNames) { Descriptors = rule.Kind is CssRuleKind.FontFace or CssRuleKind.Page })
        {
            ParentRule = wrapper,
        };
    }

    /// <summary>The rule text of insertRule, checked for a style rule's selector (else a SyntaxError, as in Chrome).</summary>
    private string CheckedRule(string text, CssStyleSheet sheet, string method)
    {
        if (CssomRules.HasInvalidSelector(text, sheet, Host.IsValidSelector))
        {
            throw DomError("SyntaxError", $"Failed to execute '{method}' on 'CSSStyleSheet': Failed to parse the rule '{text}'.");
        }

        return text;
    }

    /// <summary>A rule's cssText as Chrome writes it: the declarations as the cascade parses them.</summary>
    private string RuleText(CssRuleModel rule) =>
        rule.ToCssText(declarations => StyleDeclarationBlock.Serialize(declarations.Length == 0 ? [] : ParseCss(declarations)));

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
        thisObject is CssRuleWrapper wrapper && wrapper.Bindings == this ? wrapper.Rule : throw TypeError("Illegal invocation");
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
internal sealed class CssRuleWrapper : ObjectInstance
{
    public CssRuleWrapper(DomBindings bindings, CssRuleModel rule, ObjectInstance prototype) : base(bindings.Engine)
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

    public IReadOnlyList<string> Media => CssomRules.Media(read());

    public void Write(string text) => write(text);

    public override int Length => Media.Count;

    public override JsValue? Item(int index)
    {
        var media = Media;
        return index >= 0 && index < media.Count ? new JsString(media[index]) : null;
    }
}
