using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// <see cref="IStyleEngine"/>: the own user-agent style sheet (embedded, after the Rendering section of the HTML standard),
/// the given sheets, the presentational hints of HTML attributes and the style attributes, cascaded by origin, importance, specificity and order, inherited and computed
/// into <see cref="ComputedStyle"/> on <see cref="Element.StyleData"/>. The user-agent sheet always comes first; callers pass
/// the page's sheets (and the targets of @import, fetched by the caller, before the sheet that imports them).
/// </summary>
public sealed class AngleSharpStyleEngine : IStyleEngine
{
    private readonly ICssParser _parser;
    private readonly StyleSheet _userAgentSheet;
    private readonly ConditionalWeakTable<Document, DocumentState> _documents = [];

    public AngleSharpStyleEngine(ICssParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
        _userAgentSheet = parser.ParseStyleSheet(UserAgentStyleSheet.Text, new CssParseOptions(UserAgentStyleSheet.BaseUrl, CssOrigin.UserAgent));
    }

    public void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sheets);
        var state = _documents.GetOrCreateValue(document);
        state.Sheets = [_userAgentSheet, .. sheets];
        state.Rules = null;
        document.MarkSubtreeStyleDirty();
    }

    /// <summary>How many elements the last <see cref="UpdateStyles"/> recomputed (for tests of the invalidation).</summary>
    internal int RestyledElements { get; private set; }

    public bool Matches(SelectorList selectors, Element element)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        ArgumentNullException.ThrowIfNull(element);
        return SelectorMatcher.MatchesAny(selectors, element);
    }

    public void UpdateStyles(Document document, in StyleEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(document);
        RestyledElements = 0;
        var state = _documents.GetOrCreateValue(document);
        state.Sheets ??= [_userAgentSheet];
        var full = !state.Updated || state.Environment != environment;
        if (state.Rules is null || state.Environment != environment)
        {
            state.Rules = new RuleSet(state.Sheets, environment);
            full = true;
        }

        state.Environment = environment;
        state.Updated = true;
        var context = new StyleContext(environment, document.DocumentElement is { } root ? root : null);
        if (full || (document.Flags & (NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0)
        {
            UpdateChildren(document, null, full || (document.Flags & NodeFlags.SubtreeStyleDirty) != 0, state.Rules, context);
        }

        document.ClearStyleFlags();
    }

    // The DOM's dirty flags are coarse (design 2.6), so the engine is conservative itself: a dirty element is recomputed
    // with its whole subtree (attribute selectors with descendant or child combinators), and every following sibling with
    // its subtree is recomputed too (sibling combinators look at preceding siblings). A changed element state (hover, focus)
    // recomputes only as far as the sheets' selectors test the changed state flags: the element, its subtree, its following siblings.
    private void UpdateChildren(Node parentNode, ComputedStyle? parentStyle, bool forced, RuleSet rules, StyleContext context)
    {
        var siblingDirty = false;
        foreach (var child in parentNode.ChildNodes)
        {
            if (child is Element element)
            {
                var dirty = (element.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0
                    || (element.ChangedState & rules.SiblingStates) != ElementState.None;
                Update(element, parentStyle, forced || siblingDirty, rules, context);
                siblingDirty |= dirty;
            }
        }
    }

    private void Update(Element element, ComputedStyle? parent, bool forced, RuleSet rules, StyleContext context)
    {
        var flags = element.Flags;
        var changedState = element.ChangedState;
        var subtree = forced || (flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0
            || (changedState & rules.AncestorStates) != ElementState.None;
        var old = ElementStyle.Of(element);
        var changed = false;
        if (subtree || old is null || (changedState & rules.SubjectStates) != ElementState.None)
        {
            RestyledElements++;
            var style = Compute(element, parent, rules, context);
            changed = old is null || !Equals(old.Style, style.Style) || !Equals(old.Before, style.Before) || !Equals(old.After, style.After) || old.Selection != style.Selection;
            element.StyleData = changed ? style : old;
        }

        if (subtree || changed || (flags & NodeFlags.ChildStyleDirty) != 0)
        {
            // A changed parent style can change inherited values and em-based lengths of every child.
            UpdateChildren(element, ElementStyle.Of(element)!.Style, subtree || changed, rules, context);
        }

        element.ClearStyleFlags();
        element.ClearChangedState();
    }

    public IReadOnlyList<ComputedKeyframe> ResolveKeyframes(Element element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(name);
        if (!_documents.TryGetValue(element.NodeDocument, out var state) || state.Rules is not { } rules
            || !rules.Keyframes.TryGetValue(name, out var rule))
        {
            return [];
        }

        // Keyframes of the same offset merge, the later declaration of a property winning (CSS Animations 1, §3).
        var byOffset = new SortedDictionary<float, Dictionary<PropertyId, CssValue>>();
        foreach (var keyframe in rule.Keyframes)
        {
            foreach (var offset in keyframe.Offsets)
            {
                if (!byOffset.TryGetValue(offset, out var declarations))
                {
                    byOffset[offset] = declarations = [];
                }

                foreach (var declaration in keyframe.Declarations.Declarations)
                {
                    declarations[declaration.Property] = declaration.Value;
                }
            }
        }

        var document = element.NodeDocument;
        var context = new StyleContext(state.Environment, document.DocumentElement is { } root ? root : null);
        var parent = element.ParentNode is Element parentElement ? ElementStyle.Of(parentElement)?.Style : null;
        var matched = rules.Match(element);
        var styleAttribute = element.GetAttribute("style") is { } text && element.IsHtml
            ? _parser.ParseDeclarations(text, new CssParseOptions(document.Url, CssOrigin.Author) { Mode = document.Mode })
            : null;
        var hints = PresentationalHints.Of(element, _parser, context.Environment);
        var result = new List<ComputedKeyframe>(byOffset.Count);
        foreach (var (offset, declarations) in byOffset)
        {
            EasingFunction? easing = declarations.Remove(PropertyId.AnimationTimingFunction, out var timing)
                && timing is CssList { Items: [CssEasing first, ..] } ? first.Value : null;
            var style = ComputeWithVariables(element, parent, matched, PseudoElement.None, hints, styleAttribute, context, declarations);
            result.Add(new ComputedKeyframe(offset, style, declarations.Keys.ToHashSet(), easing));
        }

        return result;
    }

    private ElementStyle Compute(Element element, ComputedStyle? parent, RuleSet rules, StyleContext context)
    {
        var matched = rules.Match(element);
        var styleAttribute = element.GetAttribute("style") is { } text && element.IsHtml
            ? _parser.ParseDeclarations(text, new CssParseOptions(element.NodeDocument.Url, CssOrigin.Author) { Mode = element.NodeDocument.Mode })
            : null;
        var hints = PresentationalHints.Of(element, _parser, context.Environment);
        var style = ComputeWithVariables(element, parent, matched, PseudoElement.None, hints, styleAttribute, context);
        return new ElementStyle(
            style,
            ComputePseudo(element, style, matched, PseudoElement.Before, context),
            ComputePseudo(element, style, matched, PseudoElement.After, context),
            ComputeSelection(element, style, matched, context));
    }

    // ::selection (#1183): only the text colour and the background colour count, and only when a rule sets them.
    private SelectionStyle? ComputeSelection(Element element, ComputedStyle style, List<MatchedRule> matched, StyleContext context)
    {
        if (!matched.Exists(m => m.Selector.PseudoElement == PseudoElement.Selection))
        {
            return null;
        }

        var computed = ComputeWithVariables(element, style, matched, PseudoElement.Selection, null, null, context, out var values);
        return new SelectionStyle(
            values.ContainsKey(PropertyId.Color) ? computed.Color : null,
            values.ContainsKey(PropertyId.BackgroundColor) ? computed.BackgroundColor : null);
    }

    private ComputedStyle? ComputePseudo(Element element, ComputedStyle style, List<MatchedRule> matched, PseudoElement pseudo, StyleContext context)
    {
        if (!matched.Exists(m => m.Selector.PseudoElement == pseudo) || style.Display == Display.None)
        {
            return null;
        }

        var computed = ComputeWithVariables(element, style, matched, pseudo, null, null, context);
        return computed.Content is null || computed.Display == Display.None ? null : computed;
    }

    // Custom properties and var() (#1144): the custom properties first, then var() substituted into the cascaded values.
    // A keyframe's declarations (overlay) sit above the normal declarations (animation origin, CSS Cascade 5, 6.1).
    private ComputedStyle ComputeWithVariables(Element element, ComputedStyle? parent, List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute, StyleContext context, Dictionary<PropertyId, CssValue>? overlay = null) =>
        ComputeWithVariables(element, parent, matched, pseudo, hints, styleAttribute, context, out _, overlay);

    private ComputedStyle ComputeWithVariables(Element element, ComputedStyle? parent, List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute, StyleContext context, out Dictionary<PropertyId, CssValue> values, Dictionary<PropertyId, CssValue>? overlay = null)
    {
        var customProperties = VarSubstitution.CustomProperties(matched, pseudo, styleAttribute, (parent ?? ComputedStyle.Initial).CustomProperties);
        values = Cascade(matched, pseudo, hints, styleAttribute);
        foreach (var (property, value) in overlay ?? [])
        {
            values[property] = value;
        }

        VarSubstitution.Substitute(values, customProperties, _parser, element.NodeDocument.Mode);
        var style = StyleComputer.Compute(element, parent, values, context, pseudo != PseudoElement.None);
        return ReferenceEquals(style.CustomProperties, customProperties) ? style : style with { CustomProperties = customProperties };
    }

    // CSS Cascade 5, 6.1: origin and importance, then the style attribute, cascade layers, specificity and order.
    // The winning declaration per property is the last one in this order. Presentational hints are author declarations
    // with specificity 0 before every author sheet and layer (HTML standard, 15.1), so any author rule overrides them.
    private static Dictionary<PropertyId, CssValue> Cascade(List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute)
    {
        var entries = new List<(int Rank, bool StyleAttribute, int Layer, Specificity Specificity, int Order, int Index, Declaration Declaration)>();
        foreach (var rule in matched)
        {
            if (rule.Selector.PseudoElement != pseudo)
            {
                continue;
            }

            var declarations = rule.Declarations.Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                // Important declarations reverse the layer order: the first layer wins, unlayered rules lose (Cascade 5, 6.4).
                var important = declarations[i].Important;
                var layer = important ? -rule.Layer.Rank : rule.Layer.Rank;
                entries.Add((Rank(rule.Origin, important), false, layer, rule.Selector.Specificity, rule.Order, i, declarations[i]));
            }
        }

        if (hints is not null)
        {
            var declarations = hints.Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                entries.Add((Rank(CssOrigin.Author, important: false), false, int.MinValue, default, -1, i, declarations[i]));
            }
        }

        if (styleAttribute is not null)
        {
            var declarations = styleAttribute.Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                entries.Add((Rank(CssOrigin.Author, declarations[i].Important), true, 0, default, int.MaxValue, i, declarations[i]));
            }
        }

        entries.Sort((a, b) =>
        {
            var result = a.Rank.CompareTo(b.Rank);
            if (result == 0)
            {
                result = a.StyleAttribute.CompareTo(b.StyleAttribute);
            }

            if (result == 0)
            {
                result = a.Layer.CompareTo(b.Layer);
            }

            if (result == 0)
            {
                result = a.Specificity.CompareTo(b.Specificity);
            }

            if (result == 0)
            {
                result = a.Order.CompareTo(b.Order);
            }

            return result == 0 ? a.Index.CompareTo(b.Index) : result;
        });

        var winners = new Dictionary<PropertyId, CssValue>();
        foreach (var entry in entries)
        {
            winners[entry.Declaration.Property] = entry.Declaration.Value;
        }

        return winners;
    }

    internal static int Rank(CssOrigin origin, bool important) => (origin, important) switch
    {
        (CssOrigin.UserAgent, false) => 0,
        (CssOrigin.User, false) => 1,
        (CssOrigin.Author, false) => 2,
        (CssOrigin.Author, true) => 3,
        (CssOrigin.User, true) => 4,
        _ => 5,
    };

    private sealed class DocumentState
    {
        public IReadOnlyList<StyleSheet>? Sheets { get; set; }

        public RuleSet? Rules { get; set; }

        public StyleEnvironment Environment { get; set; }

        public bool Updated { get; set; }
    }
}

internal readonly record struct MatchedRule(ComplexSelector Selector, DeclarationBlock Declarations, CssOrigin Origin, int Order, CascadeLayer Layer);

internal sealed record StyleContext(StyleEnvironment Environment, Element? Root);

/// <summary>The embedded user-agent style sheet.</summary>
internal static class UserAgentStyleSheet
{
    public static readonly Url BaseUrl = Url.TryParse("about:blank", null, out var url) ? url! : throw new InvalidOperationException();

    public static string Text { get; } = Load();

    private static string Load()
    {
        using var stream = typeof(UserAgentStyleSheet).Assembly.GetManifestResourceStream("ManagedWebEngine.Css.AngleSharp.UserAgent.css")
            ?? throw new InvalidOperationException("The user-agent style sheet is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
