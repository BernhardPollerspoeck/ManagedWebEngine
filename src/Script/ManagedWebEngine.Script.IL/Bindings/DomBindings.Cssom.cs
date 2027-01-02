using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>A live CSSRuleList over a sheet's or a rule's rules.</summary>
internal sealed class RuleListData(Func<IReadOnlyList<CssRuleModel>> rules)
{
    public IReadOnlyList<CssRuleModel> Items => rules();
}

/// <summary>A live StyleSheetList of a document or shadow root.</summary>
internal sealed class SheetListData(Node root)
{
    public IReadOnlyList<CssStyleSheet> Items => CssomRules.SheetsOf(root);
}

/// <summary>A MediaList over a text it reads and writes (a media attribute, a constructed sheet's media, a rule's prelude).</summary>
internal sealed class MediaListData(Func<string> read, Action<string> write)
{
    public IReadOnlyList<string> Media => CssomRules.Media(read());

    public string Text => string.Join(", ", Media);

    public void Write(string text) => write(text);
}

/// <summary>
/// The CSSOM core (#1576, as Jint's CssomBinding of #1452): StyleSheet and CSSStyleSheet (constructed, and the sheets of style
/// and link elements: <c>style.sheet</c>, <c>link.sheet</c>, <c>document.styleSheets</c>, <c>shadowRoot.styleSheets</c>),
/// StyleSheetList, CSSRuleList, MediaList and the rule interfaces, over the DOM's mutable rule model
/// (<see cref="CssStyleSheet"/>), with the engine-neutral steps of <see cref="CssomRules"/>; a change marks the sheet's scope
/// dirty and Core parses its text again before the next style update. <c>document.domain</c> too.
/// </summary>
internal sealed partial class DomBindings
{
    private readonly ConditionalWeakTable<object, RuleListData> _ruleLists = new();
    private readonly ConditionalWeakTable<object, MediaListData> _mediaLists = new();
    private readonly ConditionalWeakTable<Node, SheetListData> _sheetLists = new();
    private readonly ConditionalWeakTable<CssRuleModel, StyleData> _ruleStyles = new();

    private IEnumerable<InterfaceDefinition> CssomInterfaces()
    {
        yield return new InterfaceDefinition("StyleSheet", null, 0, null,
        [
            new AttributeMember("type", self => Branded<CssStyleSheet>(self, "text/css")),
            new AttributeMember("href", self => (object?)This<CssStyleSheet>(self).Href ?? null!),
            new AttributeMember("ownerNode", self => Wrap(This<CssStyleSheet>(self).OwnerNode)),
            new AttributeMember("parentStyleSheet", self => Branded<CssStyleSheet>(self, (object)null!)),
            new AttributeMember("title", self => (object?)CssomRules.Title(This<CssStyleSheet>(self)) ?? null!),
            new AttributeMember("media", self => Wrap(SheetMedia(This<CssStyleSheet>(self))),
                (self, value) => SheetMedia(This<CssStyleSheet>(self)).Write(NullToEmpty(value))),
            new AttributeMember("disabled", self => This<CssStyleSheet>(self).Disabled,
                (self, value) => This<CssStyleSheet>(self).Disabled = WebIdl.Boolean(value)),
        ]);
        yield return new InterfaceDefinition("CSSStyleSheet", "StyleSheet", 0, args =>
        {
            var sheet = new CssStyleSheet();
            var options = WebIdl.Dictionary(WebIdl.Arg(args, 0), "CSSStyleSheet", "constructor", "CSSStyleSheetInit");
            if (WebIdl.Member(options, "media") is not Undefined and var media)
            {
                sheet.ConstructedMedia = media is JsObject list && Operations.Get(list, "mediaText") is string text ? text : WebIdl.DomString(media);
            }

            sheet.Disabled = WebIdl.Boolean(WebIdl.Member(options, "disabled"));
            return sheet;
        },
        [
            new AttributeMember("ownerRule", self => Branded<CssStyleSheet>(self, (object)null!)),
            new AttributeMember("cssRules", self => Wrap(RuleList(ReadableSheet(self, "cssRules")))),
            new AttributeMember("rules", self => Wrap(RuleList(ReadableSheet(self, "rules")))),
            new OperationMember("insertRule", 1, (self, args) =>
            {
                var sheet = ReadableSheet(self, "insertRule");
                WebIdl.Require(args, 1, "CSSStyleSheet", "insertRule");
                var text = CheckedRule(WebIdl.DomString(args[0]), sheet, "insertRule");
                return (double)sheet.InsertRule(text, args.Length > 1 ? ClampOffset(args[1]) : 0);
            }),
            new OperationMember("deleteRule", 1, (self, args) =>
            {
                var sheet = ReadableSheet(self, "deleteRule");
                WebIdl.Require(args, 1, "CSSStyleSheet", "deleteRule");
                sheet.DeleteRule(ClampOffset(args[0]));
                return Undefined.Value;
            }),
            new OperationMember("addRule", 0, (self, args) =>
            {
                // The legacy addRule (CSSOM): "selector { block }" inserted at the index, at the end by default; returns -1.
                var sheet = ReadableSheet(self, "addRule");
                var selector = args.Length > 0 ? WebIdl.DomString(args[0]) : "undefined";
                var block = args.Length > 1 ? WebIdl.DomString(args[1]) : "undefined";
                var index = WebIdl.Arg(args, 2) is Undefined ? sheet.Rules.Count : ClampOffset(args[2]);
                sheet.InsertRule(CheckedRule(selector + " { " + block + " }", sheet, "addRule"), index);
                return -1.0;
            }),
            new OperationMember("removeRule", 0, (self, args) =>
            {
                ReadableSheet(self, "removeRule").DeleteRule(args.Length > 0 ? ClampOffset(args[0]) : 0);
                return Undefined.Value;
            }),
            new OperationMember("replaceSync", 1, (self, args) =>
            {
                var sheet = ConstructedSheet(self, "replaceSync");
                WebIdl.Require(args, 1, "CSSStyleSheet", "replaceSync");
                sheet.Text = WebIdl.DomString(args[0]);
                return Undefined.Value;
            }),
            new OperationMember("replace", 1, (self, args) =>
            {
                var promise = Operations.Get(Realm.GlobalObject, "Promise");
                try
                {
                    var sheet = ConstructedSheet(self, "replace");
                    WebIdl.Require(args, 1, "CSSStyleSheet", "replace");
                    sheet.Text = WebIdl.DomString(args[0]);
                }
                catch (JsThrow exception)
                {
                    return Operations.Call(Operations.Get(promise, "reject"), promise, [exception.Value], "Promise.reject");
                }
                catch (Exception exception) when (exception is DomException or BindingError)
                {
                    // Rejected with the error the member's own error handling would throw (#1622: no second Guard).
                    return Operations.Call(Operations.Get(promise, "reject"), promise, [ToJsThrow(exception).Value], "Promise.reject");
                }

                return Operations.Call(Operations.Get(promise, "resolve"), promise, [self], "Promise.resolve");
            }),
        ]);

        yield return new InterfaceDefinition("StyleSheetList", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<SheetListData>(self).Items.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var items = This<SheetListData>(self).Items;
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < items.Count ? Wrap(items[(int)index]) : null!;
            }),
            .. ArrayIteration(withForEach: false),
        ]);
        yield return new InterfaceDefinition("CSSRuleList", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<RuleListData>(self).Items.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var items = This<RuleListData>(self).Items;
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < items.Count ? Wrap(items[(int)index]) : null!;
            }),
            .. ArrayIteration(withForEach: false),
        ]);
        yield return new InterfaceDefinition("MediaList", null, 0, null,
        [
            new AttributeMember("mediaText", self => This<MediaListData>(self).Text,
                (self, value) => This<MediaListData>(self).Write(NullToEmpty(value))),
            new AttributeMember("length", self => (double)This<MediaListData>(self).Media.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var media = This<MediaListData>(self).Media;
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < media.Count ? media[(int)index] : null!;
            }),
            new OperationMember("toString", 0, (self, _) => This<MediaListData>(self).Text),
            new OperationMember("appendMedium", 1, (self, args) =>
            {
                var list = This<MediaListData>(self);
                WebIdl.Require(args, 1, "MediaList", "appendMedium");
                if (CssomRules.AppendMedium(list.Media, WebIdl.DomString(args[0])) is { } text)
                {
                    list.Write(text);
                }

                return Undefined.Value;
            }),
            new OperationMember("deleteMedium", 1, (self, args) =>
            {
                var list = This<MediaListData>(self);
                WebIdl.Require(args, 1, "MediaList", "deleteMedium");
                list.Write(CssomRules.DeleteMedium(list.Media, WebIdl.DomString(args[0])));
                return Undefined.Value;
            }),
            .. ArrayIteration(withForEach: false),
        ]);

        // The rule interfaces (CSSOM 6.4, CSS Conditional 3/5, CSS Cascade 5, CSS Animations 1, CSS Fonts 4).
        yield return new InterfaceDefinition("CSSRule", null, 0, null,
        [
            .. CssomRules.RuleTypes.Select(type => new ConstantMember(type.Name, type.Value)),
            new AttributeMember("type", self => (double)CssomRules.RuleType(This<CssRuleModel>(self))),
            new AttributeMember("cssText", self => RuleText(This<CssRuleModel>(self)), (self, _) => This<CssRuleModel>(self)),
            new AttributeMember("parentRule", self => Wrap(This<CssRuleModel>(self).ParentRule)),
            new AttributeMember("parentStyleSheet", self => Wrap(This<CssRuleModel>(self).ParentStyleSheet)),
        ]);
        yield return new InterfaceDefinition("CSSGroupingRule", "CSSRule", 0, null,
        [
            new AttributeMember("cssRules", self => Wrap(RuleList(This<CssRuleModel>(self)))),
            new OperationMember("insertRule", 1, (self, args) =>
            {
                var target = This<CssRuleModel>(self);
                WebIdl.Require(args, 1, "CSSGroupingRule", "insertRule");
                var text = CheckedRule(WebIdl.DomString(args[0]), target.ParentStyleSheet, "insertRule");
                return (double)target.InsertRule(text, args.Length > 1 ? ClampOffset(args[1]) : 0);
            }),
            new OperationMember("deleteRule", 1, (self, args) =>
            {
                var target = This<CssRuleModel>(self);
                WebIdl.Require(args, 1, "CSSGroupingRule", "deleteRule");
                target.DeleteRule(ClampOffset(args[0]));
                return Undefined.Value;
            }),
        ]);
        yield return new InterfaceDefinition("CSSConditionRule", "CSSGroupingRule", 0, null,
        [
            new AttributeMember("conditionText", self => This<CssRuleModel>(self).Prelude),
        ]);
        yield return new InterfaceDefinition("CSSMediaRule", "CSSConditionRule", 0, null,
        [
            new AttributeMember("media", self =>
            {
                var target = This<CssRuleModel>(self);
                return Wrap(_mediaLists.GetValue(target, _ => new MediaListData(() => target.Prelude, text => target.Prelude = text)));
            }),
        ]);
        yield return new InterfaceDefinition("CSSSupportsRule", "CSSConditionRule", 0, null, []);
        yield return new InterfaceDefinition("CSSContainerRule", "CSSConditionRule", 0, null,
        [
            new AttributeMember("containerName", self => CssomRules.ContainerParts(This<CssRuleModel>(self).Prelude).Name),
            new AttributeMember("containerQuery", self => CssomRules.ContainerParts(This<CssRuleModel>(self).Prelude).Query),
        ]);
        yield return new InterfaceDefinition("CSSLayerBlockRule", "CSSGroupingRule", 0, null,
        [
            new AttributeMember("name", self => This<CssRuleModel>(self).Prelude),
        ]);
        yield return new InterfaceDefinition("CSSLayerStatementRule", "CSSRule", 0, null,
        [
            new AttributeMember("nameList", self =>
            {
                var array = new JsArray(Realm.ArrayPrototype);
                array.Items.AddRange(CssomRules.LayerNames(This<CssRuleModel>(self).Prelude));
                return array;
            }),
        ]);
        yield return new InterfaceDefinition("CSSStyleRule", "CSSRule", 0, null,
        [
            new AttributeMember("selectorText", self => This<CssRuleModel>(self).Prelude, (self, value) =>
            {
                var target = This<CssRuleModel>(self);
                var text = WebIdl.DomString(value);
                if (Host.IsValidSelector(text))
                {
                    target.Prelude = text;
                }
            }),
            new AttributeMember("style", self => Wrap(RuleStyle(This<CssRuleModel>(self)))),
        ]);
        yield return new InterfaceDefinition("CSSPageRule", "CSSGroupingRule", 0, null,
        [
            new AttributeMember("selectorText", self => This<CssRuleModel>(self).Prelude,
                (self, value) => This<CssRuleModel>(self).Prelude = WebIdl.DomString(value)),
            new AttributeMember("style", self => Wrap(RuleStyle(This<CssRuleModel>(self)))),
        ]);
        yield return new InterfaceDefinition("CSSFontFaceRule", "CSSRule", 0, null,
        [
            new AttributeMember("style", self => Wrap(RuleStyle(This<CssRuleModel>(self)))),
        ]);
        yield return new InterfaceDefinition("CSSImportRule", "CSSRule", 0, null,
        [
            new AttributeMember("href", self => CssomRules.ImportParts(This<CssRuleModel>(self).Prelude).Href),
            new AttributeMember("media", self =>
            {
                var target = This<CssRuleModel>(self);
                return Wrap(_mediaLists.GetValue(target, _ => new MediaListData(() => CssomRules.ImportParts(target.Prelude).Media, _ => { })));
            }),
            new AttributeMember("layerName", self => (object?)CssomRules.ImportParts(This<CssRuleModel>(self).Prelude).Layer ?? null!),
            new AttributeMember("supportsText", self => Branded<CssRuleModel>(self, (object)null!)),
            new AttributeMember("styleSheet", self => Branded<CssRuleModel>(self, (object)null!)),
        ]);
        yield return new InterfaceDefinition("CSSNamespaceRule", "CSSRule", 0, null,
        [
            new AttributeMember("prefix", self => CssomRules.NamespacePrefix(This<CssRuleModel>(self).Prelude)),
            new AttributeMember("namespaceURI", self => CssomRules.NamespaceUri(This<CssRuleModel>(self).Prelude)),
        ]);
        yield return new InterfaceDefinition("CSSKeyframesRule", "CSSRule", 0, null,
        [
            new AttributeMember("name", self => CssomRules.Unquote(This<CssRuleModel>(self).Prelude),
                (self, value) => This<CssRuleModel>(self).Prelude = WebIdl.DomString(value)),
            new AttributeMember("cssRules", self => Wrap(RuleList(This<CssRuleModel>(self)))),
            new AttributeMember("length", self => (double)This<CssRuleModel>(self).Children!.Count),
            new OperationMember("appendRule", 1, (self, args) =>
            {
                var target = This<CssRuleModel>(self);
                WebIdl.Require(args, 1, "CSSKeyframesRule", "appendRule");
                target.AppendKeyframe(WebIdl.DomString(args[0]));
                return Undefined.Value;
            }),
            new OperationMember("deleteRule", 1, (self, args) =>
            {
                var target = This<CssRuleModel>(self);
                WebIdl.Require(args, 1, "CSSKeyframesRule", "deleteRule");
                var index = CssomRules.FindKeyframe(target, WebIdl.DomString(args[0]));
                if (index >= 0)
                {
                    target.DeleteRule(index);
                }

                return Undefined.Value;
            }),
            new OperationMember("findRule", 1, (self, args) =>
            {
                var target = This<CssRuleModel>(self);
                WebIdl.Require(args, 1, "CSSKeyframesRule", "findRule");
                var index = CssomRules.FindKeyframe(target, WebIdl.DomString(args[0]));
                return index >= 0 ? Wrap(target.Children![index]) : null!;
            }),
        ]);
        yield return new InterfaceDefinition("CSSKeyframeRule", "CSSRule", 0, null,
        [
            new AttributeMember("keyText", self => This<CssRuleModel>(self).Prelude,
                (self, value) => This<CssRuleModel>(self).Prelude = WebIdl.DomString(value)),
            new AttributeMember("style", self => Wrap(RuleStyle(This<CssRuleModel>(self)))),
        ]);
    }

    /// <summary>Puts the sheets of style and link elements, of the document and of shadow roots, and document.domain on their prototypes.</summary>
    private void SetUpCssom()
    {
        DefineMembers(_prototypes["HTMLStyleElement"],
            [new AttributeMember("sheet", self => Wrap(CssStyleSheet.OfStyleElement(This<Element>(self))))], null);
        DefineMembers(_prototypes["HTMLLinkElement"],
            [new AttributeMember("sheet", self => Wrap(CssomRules.LinkSheet(This<Element>(self))))], null);
        DefineMembers(_prototypes["Document"],
        [
            new AttributeMember("styleSheets", self => Wrap(SheetList(This<Document>(self)))),
            new AttributeMember("domain", self => This<Document>(self).Origin is { IsOpaque: false } origin ? origin.Host : string.Empty,
                (self, value) => Host.SetDocumentDomain(This<Document>(self), WebIdl.DomString(value))),
            AdoptedStyleSheets("Document", self => This<Document>(self)),
        ], null);
        DefineMembers(_prototypes["ShadowRoot"],
        [
            new AttributeMember("styleSheets", self => Wrap(SheetList(This<ShadowRoot>(self)))),
            AdoptedStyleSheets("ShadowRoot", self => This<ShadowRoot>(self)),
        ], null);
    }

    // adoptedStyleSheets of Document and ShadowRoot: a new array of the sheets, and the setter that checks and sets them;
    // AdoptedStyleSheetsScript makes them an observable array (#1606).
    private AttributeMember AdoptedStyleSheets(string interfaceName, Func<object, Node> root) => new("adoptedStyleSheets", self =>
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(CssomRules.AdoptedSheets(root(self)).Select(Wrap));
        return array;
    }, (self, value) =>
    {
        var target = root(self);
        CssomRules.SetAdoptedSheets(target, WebIdl.Sequence(value, item => item is HostObject { Target: CssStyleSheet sheet } wrapper && wrapper.Bindings == this
            ? sheet.IsConstructed
                ? sheet
                : throw DomError("NotAllowedError", $"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}': Can't adopt non-constructed stylesheets.")
            : throw Operations.TypeError($"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}': Failed to convert value to 'CSSStyleSheet'."),
            $"Failed to set the 'adoptedStyleSheets' property on '{interfaceName}'"));
    });

    private SheetListData SheetList(Node root) => _sheetLists.GetValue(root, key => new SheetListData(key));

    private RuleListData RuleList(CssStyleSheet sheet) => _ruleLists.GetValue(sheet, _ => new RuleListData(() => sheet.Rules));

    private RuleListData RuleList(CssRuleModel rule) => _ruleLists.GetValue(rule, _ => new RuleListData(() => rule.Children ?? []));

    private MediaListData SheetMedia(CssStyleSheet sheet) =>
        _mediaLists.GetValue(sheet, _ => new MediaListData(() => CssomRules.SheetMedia(sheet), text => CssomRules.SetSheetMedia(sheet, text)));

    /// <summary>The CSSStyleDeclaration of a rule's declarations (descriptors for @font-face and @page); its parentRule is the rule.</summary>
    private StyleData RuleStyle(CssRuleModel rule) => _ruleStyles.GetValue(rule, key => new StyleData(null,
        new StyleDeclarationBlock(() => key.Declarations, key.SetDeclarations, ParseCss, CssNames) { Descriptors = key.Kind is CssRuleKind.FontFace or CssRuleKind.Page },
        key));

    /// <summary>A rule's cssText as Chrome writes it: the declarations as the cascade parses them.</summary>
    private string RuleText(CssRuleModel rule) =>
        rule.ToCssText(declarations => StyleDeclarationBlock.Serialize(declarations.Length == 0 ? [] : ParseCss(declarations)));

    /// <summary>The rule text of insertRule, checked for a style rule's selector (else a SyntaxError, as in Chrome).</summary>
    private string CheckedRule(string text, CssStyleSheet sheet, string method) =>
        CssomRules.HasInvalidSelector(text, sheet, Host.IsValidSelector)
            ? throw DomError("SyntaxError", $"Failed to execute '{method}' on 'CSSStyleSheet': Failed to parse the rule '{text}'.")
            : text;

    /// <summary>The sheet, if scripts may read its rules (CSSOM: a SecurityError for a sheet that is not origin-clean).</summary>
    private CssStyleSheet ReadableSheet(object self, string member)
    {
        var sheet = This<CssStyleSheet>(self);
        return sheet.OriginClean
            ? sheet
            : throw DomError("SecurityError", member is "cssRules" or "rules"
                ? $"Failed to read the '{member}' property from 'CSSStyleSheet': Cannot access rules"
                : $"Failed to execute '{member}' on 'CSSStyleSheet': Cannot access StyleSheet to {member}");
    }

    private CssStyleSheet ConstructedSheet(object self, string method)
    {
        var sheet = This<CssStyleSheet>(self);
        return sheet.IsConstructed
            ? sheet
            : throw DomError("NotAllowedError", $"Failed to execute '{method}' on 'CSSStyleSheet': Can't call {method} on non-constructed CSSStyleSheets.");
    }
}
