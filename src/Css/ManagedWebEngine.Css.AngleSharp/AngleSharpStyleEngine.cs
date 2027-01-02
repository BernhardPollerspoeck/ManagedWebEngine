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
    private readonly ConditionalWeakTable<ShadowRoot, ShadowState> _shadowRoots = [];

    // Per element, which of the rule set's :has() compounds it matched when it was last checked (#1234).
    private readonly ConditionalWeakTable<Element, HasMatches> _hasMatches = [];

    // The parse caches of the restyle (#1617, contracts.md 9.151): style attributes, presentational hints and var()
    // substitutions (as "property: substituted text"), each by its text, base URL and mode. Fixed budgets of entries and of
    // characters, least recently used entries go; a text longer than MaxCachedText is parsed without the cache.
    internal const int MaxCachedText = 4096;
    private readonly LruCache<(string Text, Url BaseUrl, DocumentMode Mode), DeclarationBlock> _styleAttributes = new(2048, 128 * 1024, MaxCachedText);
    private readonly LruCache<(string Text, Url BaseUrl, DocumentMode Mode), DeclarationBlock> _hints = new(512, 32 * 1024, MaxCachedText);
    private readonly LruCache<(string Text, Url BaseUrl, DocumentMode Mode), DeclarationBlock> _substitutions = new(4096, 256 * 1024, MaxCachedText);

    /// <summary>How many times the parser was asked for the declarations of a style attribute, a hint or a var() substitution (for the cache tests).</summary>
    internal int DeclarationParses { get; private set; }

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
        IReadOnlyList<StyleSheet> all = [_userAgentSheet, .. sheets];
        var old = state.Sheets;
        state.Sheets = all;
        if (state.Updated && state.Rules is { } rules && old is not null)
        {
            var reason = ApplySheetChange(old, all, rules, state.Environment, document, state.ContainerSizes, out var rebuilt);
            LastFullRestyleReason = reason;
            if (reason is null)
            {
                state.Rules = rebuilt ?? rules;
                return;
            }
        }

        state.Rules = null;
        document.MarkSubtreeStyleDirty(FullStyleCause.StyleSheets);
    }

    public void SetShadowStyleSheets(ShadowRoot root, IReadOnlyList<StyleSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(sheets);
        var state = _shadowRoots.GetOrCreateValue(root);
        IReadOnlyList<StyleSheet> all = [.. sheets];
        var old = state.Sheets;
        state.Sheets = all;
        if (state.Rules is { } rules && old is not null)
        {
            var reason = ApplySheetChange(old, all, rules, state.Environment, root, _documents.GetOrCreateValue(root.NodeDocument).ContainerSizes,
                out var rebuilt);
            LastFullRestyleReason = reason;
            if (reason is null)
            {
                state.Rules = rebuilt ?? rules;
                return;
            }
        }

        state.Rules = null;
        root.Host.MarkSubtreeStyleDirty(FullStyleCause.StyleSheets);
    }

    /// <summary>
    /// Why the last change of a tree's sheets restyled the whole tree (#1616): a sheet inserted in the middle of the order,
    /// removed or disabled, an @import, @layer or @keyframes rule, a universal rule, ... Null before any change and after one
    /// that restyled only the elements its rules can match. For tests and measurements.
    /// </summary>
    internal string? LastFullRestyleReason { get; private set; }

    /// <summary>
    /// Applies a change of a tree's sheets without restyling the whole tree where it can (#1616): sheets appended after the
    /// others, or rules appended to the last sheet, extend the rule set; one rule inserted into or removed from a sheet
    /// builds the rule set again (the other rules keep their relative order). Either way only the elements in the buckets
    /// of the new or removed rules (id, class, tag) are marked dirty. Sheets and rules are compared by reference: the
    /// caller passes an unchanged sheet or rule as the same instance. Returns null when applied (<paramref name="rebuilt"/>
    /// is the new rule set, or null when <paramref name="rules"/> was extended), else the reason the tree is restyled whole.
    /// </summary>
    private static string? ApplySheetChange(IReadOnlyList<StyleSheet> old, IReadOnlyList<StyleSheet> now, RuleSet rules,
        StyleEnvironment environment, Node tree, Dictionary<Element, Size> containerSizes, out RuleSet? rebuilt)
    {
        rebuilt = null;
        var prefix = 0;
        while (prefix < old.Count && prefix < now.Count && ReferenceEquals(old[prefix], now[prefix]))
        {
            prefix++;
        }

        List<(StyleSheet Sheet, IReadOnlyList<CssRule> Rules)> changed = [];
        var append = false;
        if (prefix == old.Count)
        {
            // Nothing changed, or sheets appended at the end of the order.
            for (var i = prefix; i < now.Count; i++)
            {
                changed.Add((now[i], now[i].Rules));
            }

            append = true;
        }
        else if (old.Count != now.Count)
        {
            return now.Count < old.Count ? "a sheet was removed or disabled" : "a sheet was inserted before others";
        }
        else
        {
            for (var i = prefix + 1; i < now.Count; i++)
            {
                if (!ReferenceEquals(old[i], now[i]))
                {
                    return "more than one sheet changed";
                }
            }

            var before = old[prefix].Rules;
            var after = now[prefix].Rules;
            var longer = after.Count > before.Count ? after : before;
            var shorter = after.Count > before.Count ? before : after;
            if (longer.Count != shorter.Count + 1)
            {
                return "a sheet changed in more than one rule";
            }

            var index = 0;
            while (index < shorter.Count && ReferenceEquals(shorter[index], longer[index]))
            {
                index++;
            }

            for (var i = index; i < shorter.Count; i++)
            {
                if (!ReferenceEquals(shorter[i], longer[i + 1]))
                {
                    return "a sheet changed in more than one rule";
                }
            }

            changed.Add((now[prefix], [longer[index]]));
            // A rule appended to the last sheet extends the rule set like an appended sheet.
            append = longer == after && index == after.Count - 1 && prefix == now.Count - 1;
            if (!append && rules.HasCompounds.Count > 0)
            {
                // A new rule set forgets which :has() compounds the elements matched.
                return "the sheets have :has() rules";
            }
        }

        if (changed.Count == 0)
        {
            return null;
        }

        // The changed rules alone, as a set of their own: its buckets name the elements they can match.
        var probe = new RuleSet([.. changed.Select(c => new StyleSheet(c.Rules, c.Sheet.BaseUrl, c.Sheet.Origin))], environment);
        foreach (var (_, changedRules) in changed)
        {
            if (UnsupportedRule(changedRules, environment) is { } unsupported)
            {
                return unsupported;
            }
        }

        if (probe.HasCompounds.Count > 0)
        {
            return "a new or removed rule has :has()";
        }

        if (probe.HasShadowRules)
        {
            return "a new or removed rule has :host, ::slotted() or ::part()";
        }

        if (probe.HasUniversalRules)
        {
            return "a new or removed rule is universal";
        }

        if (append)
        {
            foreach (var (sheet, changedRules) in changed)
            {
                rules.Append(sheet, changedRules);
            }
        }
        else
        {
            rebuilt = new RuleSet(now, environment) { ContainerSizes = containerSizes };
        }

        MarkCandidates(tree, probe);
        return null;
    }

    // Why rules cannot be added or removed alone: an @import, @layer or @keyframes rule, or another at-rule with an effect
    // beyond the elements its selectors match. Null if they can. A @media rule that does not match has no effect, nor have
    // @font-face and @page on the computed styles.
    private static string? UnsupportedRule(IReadOnlyList<CssRule> rules, StyleEnvironment environment)
    {
        foreach (var rule in rules)
        {
            var reason = rule switch
            {
                StyleRule => null,
                // The cascade never reads them: @font-face loads in Core, @page is read from the sheets for print.
                FontFaceRule or PageRule => null,
                MediaRule media => MediaEvaluator.Matches(media.Media, environment) ? UnsupportedRule(media.Rules, environment) : null,
                SupportsRule supports => supports.Supported ? UnsupportedRule(supports.Rules, environment) : null,
                ContainerRule container => UnsupportedRule(container.Rules, environment),
                ImportRule => "a new or removed rule is @import",
                LayerBlockRule or LayerStatementRule => "a new or removed rule is @layer",
                KeyframesRule => "a new or removed rule is @keyframes",
                _ => "a new or removed rule is " + rule.GetType().Name,
            };
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }

    // Marks the elements of the tree (the document's or a shadow tree's, not the shadow trees in it) that sit in a bucket of
    // the changed rules; a changed style restyles their descendants too.
    private static void MarkCandidates(Node tree, RuleSet probe)
    {
        var node = tree.FirstChild;
        while (node is not null)
        {
            if (node is Element element && probe.InBuckets(element))
            {
                // Only its rules changed: unlike after a DOM change, its following siblings need no restyle for it.
                element.MarkRuleStyleDirty();
            }

            if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (node != tree && node.NextSibling is null)
            {
                node = node.ParentNode!;
            }

            node = node == tree ? null : node.NextSibling;
        }
    }

    public void SetStyleAttributeFilter(Document document, Func<Element, string, bool>? allow)
    {
        ArgumentNullException.ThrowIfNull(document);
        _documents.GetOrCreateValue(document).StyleAttributeFilter = allow;
        document.MarkSubtreeStyleDirty();
    }

    public IReadOnlyList<MatchedStyleRule> GetMatchedRules(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_documents.TryGetValue(element.NodeDocument, out var state) || state.Rules is not { } rules)
        {
            return [];
        }

        var matched = MatchRules(element, ScopeOf(element, rules, state.Environment), new StyleContext(state.Environment, null))
            .Where(m => m.Selector.PseudoElement == PseudoElement.None).ToList();
        var styleAttribute = StyleAttributeOf(element);
        var hints = HintsOf(element, state.Environment);
        var entries = CascadeEntries(matched, PseudoElement.None, hints, styleAttribute);
        var winners = new Dictionary<PropertyId, (int Source, int Index)>();
        foreach (var entry in entries)
        {
            winners[entry.Declaration.Property] = (entry.Source, entry.Index);
        }

        // The rules in the cascade's order of their selectors (a rule matched by two selectors of its list counts once, at the
        // more specific one), highest precedence first.
        var ordered = matched.Select((m, i) => (Rule: m, Source: i))
            .OrderByDescending(x => (x.Rule.Origin, x.Rule.Layer.Rank, x.Rule.Selector.Specificity, x.Rule.Order), RuleOrder.Instance)
            .DistinctBy(x => x.Rule.Order)
            .ToList();
        var result = new List<MatchedStyleRule>();
        if (styleAttribute is not null)
        {
            result.Add(new MatchedStyleRule(null, null, CssOrigin.Author, Declarations(styleAttribute, StyleAttributeSource, winners)));
        }

        foreach (var (rule, source) in ordered)
        {
            result.Add(new MatchedStyleRule(rule.Rule, rule.Sheet, rule.Origin, Declarations(rule.Declarations, source, winners)));
        }

        return result;
    }

    private const int StyleAttributeSource = -1;
    private const int HintsSource = -2;

    private static MatchedDeclaration[] Declarations(DeclarationBlock block, int source, Dictionary<PropertyId, (int Source, int Index)> winners)
    {
        var declarations = block.Declarations;
        var result = new MatchedDeclaration[declarations.Count];
        for (var i = 0; i < declarations.Count; i++)
        {
            var winner = winners.GetValueOrDefault(declarations[i].Property, (int.MinValue, -1));
            result[i] = new MatchedDeclaration(declarations[i], winner != (source, i));
        }

        return result;
    }

    // Origin, then layer, specificity and source order: the order of normal declarations, used to list the rules.
    private sealed class RuleOrder : IComparer<(CssOrigin Origin, int Layer, Specificity Specificity, int Order)>
    {
        public static readonly RuleOrder Instance = new();

        public int Compare((CssOrigin Origin, int Layer, Specificity Specificity, int Order) a, (CssOrigin Origin, int Layer, Specificity Specificity, int Order) b)
        {
            var result = a.Origin.CompareTo(b.Origin);
            result = result != 0 ? result : a.Layer.CompareTo(b.Layer);
            result = result != 0 ? result : a.Specificity.CompareTo(b.Specificity);
            return result != 0 ? result : a.Order.CompareTo(b.Order);
        }
    }

    private DeclarationBlock? StyleAttributeOf(Element element) =>
        element.GetAttribute("style") is { } text && (element.IsHtml || element.NamespaceUri == Namespaces.Svg) && StyleAttributeAllowed(element, text)
            ? ParseCached(_styleAttributes, text, element.NodeDocument.Url, element.NodeDocument.Mode)
            : null;

    private DeclarationBlock? HintsOf(Element element, StyleEnvironment environment) =>
        PresentationalHints.Text(element, _parser, environment) is { } css ? ParseCached(_hints, css, element.NodeDocument.Url, element.NodeDocument.Mode) : null;

    // The declarations of one var() substitution: the unresolved value's property with the substituted text.
    private DeclarationBlock ParseSubstitution(CssUnresolved value, string text, DocumentMode mode) =>
        ParseCached(_substitutions, value.Property + ": " + text, value.BaseUrl, mode);

    // The parsed blocks are immutable records, so elements with the same text share one.
    private DeclarationBlock ParseCached(LruCache<(string Text, Url BaseUrl, DocumentMode Mode), DeclarationBlock> cache, string text, Url baseUrl, DocumentMode mode) =>
        cache.GetOrAdd((text, baseUrl, mode), text.Length, this, static (key, engine) => engine.Parse(key.Text, key.BaseUrl, key.Mode));

    private DeclarationBlock Parse(string text, Url baseUrl, DocumentMode mode)
    {
        DeclarationParses++;
        return _parser.ParseDeclarations(text, new CssParseOptions(baseUrl, CssOrigin.Author) { Mode = mode });
    }

    private bool StyleAttributeAllowed(Element element, string text) =>
        !_documents.TryGetValue(element.NodeDocument, out var state) || state.StyleAttributeFilter is not { } allow || allow(element, text);

    /// <summary>How many elements the last <see cref="UpdateStyles"/> recomputed (for tests of the invalidation).</summary>
    internal int RestyledElements { get; private set; }

    /// <summary>How many elements all <see cref="UpdateStyles"/> calls recomputed together (for tests across several updates).</summary>
    internal long TotalRestyledElements { get; private set; }

    public StyleUpdateStats LastUpdate { get; private set; }

    public bool MatchesMedia(MediaQueryList media, in StyleEnvironment environment) => MediaEvaluator.Matches(media, environment);

    public PageStyle GetPageStyle(Document document, in StyleEnvironment environment, int pageIndex, Size paper)
    {
        ArgumentNullException.ThrowIfNull(document);
        var rules = new List<PageRule>();
        if (_documents.TryGetValue(document, out var state) && state.Sheets is { } sheets)
        {
            foreach (var sheet in sheets)
            {
                CollectPageRules(sheet.Rules, environment, rules);
            }
        }

        // Paged Media 3, 7.2: :first weighs more than :left and :right, which weigh more than no selector; the later rule
        // wins among equals (a stable sort keeps the document order).
        var side = pageIndex % 2 == 0 ? PageSelector.Right : PageSelector.Left;
        var applying = rules.Where(rule => rule.Selector == PageSelector.None || rule.Selector == side
                                           || rule.Selector == PageSelector.First && pageIndex == 0)
            .OrderBy(rule => rule.Selector switch { PageSelector.None => 0, PageSelector.First => 2, _ => 1 });
        PageSize? size = null;
        var margins = new Dictionary<PropertyId, CssValue>();
        var boxValues = new SortedDictionary<PageMarginBoxName, Dictionary<PropertyId, CssValue>>();
        foreach (var rule in applying)
        {
            size = rule.Size ?? size;
            foreach (var marginRule in rule.MarginBoxes)
            {
                if (!boxValues.TryGetValue(marginRule.Name, out var values))
                {
                    boxValues[marginRule.Name] = values = [];
                }

                foreach (var declaration in marginRule.Declarations.Declarations)
                {
                    values[declaration.Property] = declaration.Value;
                }
            }

            foreach (var declaration in rule.Declarations.Declarations)
            {
                if (declaration.Property is PropertyId.MarginTop or PropertyId.MarginRight or PropertyId.MarginBottom or PropertyId.MarginLeft)
                {
                    margins[declaration.Property] = declaration.Value;
                }
            }
        }

        var env = environment;
        var box = PageBoxSize(size, paper, environment);
        var page = box ?? paper;
        return new PageStyle(box, Margin(PropertyId.MarginTop, page.Height), Margin(PropertyId.MarginRight, page.Width),
            Margin(PropertyId.MarginBottom, page.Height), Margin(PropertyId.MarginLeft, page.Width))
        {
            MarginBoxes = MarginBoxes(document, boxValues, environment),
        };

        float? Margin(PropertyId property, float basis) => margins.GetValueOrDefault(property) switch
        {
            CssLength length => MediaEvaluator.ToPx(length, env),
            CssPercentage percentage => percentage.Value * basis / 100,
            _ => null,
        };
    }

    // The margin boxes inherit from the page context, which inherits from the root element (Paged Media 3, §4.3, §5), except
    // text-align and vertical-align, which the user agent sets per box; a box whose content computes to none or normal (an
    // empty list or null here) is not generated.
    private static IReadOnlyList<PageMarginBox> MarginBoxes(Document document, SortedDictionary<PageMarginBoxName, Dictionary<PropertyId, CssValue>> boxValues,
        StyleEnvironment environment)
    {
        if (boxValues.Count == 0 || document.DocumentElement is not { } root)
        {
            return [];
        }

        var parent = ElementStyle.Of(root)?.Style;
        var result = new List<PageMarginBox>();
        foreach (var (name, values) in boxValues)
        {
            // The user agent's text-align and vertical-align of each box (§5.3, table 1) beat what the root passes down.
            var (align, vertical) = DefaultAlignment(name);
            values.TryAdd(PropertyId.TextAlign, new CssKeyword(align));
            values.TryAdd(PropertyId.VerticalAlign, new CssKeyword(vertical));
            var style = StyleComputer.Compute(root, parent, values, new StyleContext(environment, root), isPseudo: true);
            if (style.Content is { Count: > 0 })
            {
                result.Add(new PageMarginBox(name, style));
            }
        }

        return result;
    }

    private static (Keyword Align, Keyword Vertical) DefaultAlignment(PageMarginBoxName name) => name switch
    {
        PageMarginBoxName.TopLeftCorner or PageMarginBoxName.BottomLeftCorner => (Keyword.Right, Keyword.Middle),
        PageMarginBoxName.TopRightCorner or PageMarginBoxName.BottomRightCorner => (Keyword.Left, Keyword.Middle),
        PageMarginBoxName.TopLeft or PageMarginBoxName.BottomLeft => (Keyword.Left, Keyword.Middle),
        PageMarginBoxName.TopCenter or PageMarginBoxName.BottomCenter => (Keyword.Center, Keyword.Middle),
        PageMarginBoxName.TopRight or PageMarginBoxName.BottomRight => (Keyword.Right, Keyword.Middle),
        PageMarginBoxName.LeftTop or PageMarginBoxName.RightTop => (Keyword.Center, Keyword.Top),
        PageMarginBoxName.LeftMiddle or PageMarginBoxName.RightMiddle => (Keyword.Center, Keyword.Middle),
        _ => (Keyword.Center, Keyword.Bottom),
    };

    private static Size? PageBoxSize(PageSize? size, Size paper, StyleEnvironment environment)
    {
        if (size is null)
        {
            return null;
        }

        var width = size.Width is { } w ? MediaEvaluator.ToPx(w, environment) : null;
        var height = size.Height is { } h ? MediaEvaluator.ToPx(h, environment) : null;
        var box = width is { } bw && height is { } bh ? new Size(bw, bh) : paper;
        return size.Orientation switch
        {
            PageOrientation.Landscape when box.Height > box.Width => new Size(box.Height, box.Width),
            PageOrientation.Portrait when box.Width > box.Height => new Size(box.Height, box.Width),
            null when width is null => null,
            _ => box,
        };
    }

    private void CollectPageRules(IReadOnlyList<CssRule> rules, StyleEnvironment environment, List<PageRule> result)
    {
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case PageRule page:
                    result.Add(page);
                    break;
                case MediaRule media when MediaEvaluator.Matches(media.Media, environment):
                    CollectPageRules(media.Rules, environment, result);
                    break;
                case SupportsRule { Supported: true } supports:
                    CollectPageRules(supports.Rules, environment, result);
                    break;
                case LayerBlockRule layer:
                    CollectPageRules(layer.Rules, environment, result);
                    break;
            }
        }
    }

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
        var environmentChanged = state.Environment != environment;
        var full = !state.Updated || environmentChanged;
        // Why the whole document is styled again (#1613): the causes the DOM noted, the first style, a new environment.
        var causes = document.TakeFullStyleCauses();
        causes = !state.Updated ? FullStyleCause.Initial : causes | (environmentChanged ? FullStyleCause.Viewport : FullStyleCause.None);
        if (state.Rules is null || environmentChanged)
        {
            state.Rules = new RuleSet(state.Sheets, environment) { ContainerSizes = state.ContainerSizes };
            state.UsesContainerUnits = false;
            state.UserAgentRules = null;
            full = true;
        }

        state.Environment = environment;
        state.Updated = true;
        var context = new StyleContext(environment, document.DocumentElement is { } root ? root : null)
        {
            ContainerSizes = state.ContainerSizes,
            QueryContainers = state.QueryContainers,
        };
        if (full || (document.Flags & (NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0)
        {
            UpdateChildren(document, null, full || (document.Flags & NodeFlags.SubtreeStyleDirty) != 0,
                new StyleScope(state.Rules, null, null, null), context);
        }

        state.UsesContainerUnits |= context.UsesContainerUnits;
        document.ClearStyleFlags();
        LastUpdate = new StyleUpdateStats(RestyledElements, causes);
    }

    public IReadOnlyCollection<Element> GetQueryContainers(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!_documents.TryGetValue(document, out var state) || state.QueryContainers.Count == 0)
        {
            return [];
        }

        // An element taken out of the document keeps its style; it is no container of this document any more.
        state.QueryContainers.RemoveWhere(e => e.NodeDocument != document || !e.IsConnected);
        return state.QueryContainers;
    }

    public bool SetContainerSizes(Document document, IReadOnlyDictionary<Element, Size> sizes)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sizes);
        var state = _documents.GetOrCreateValue(document);
        var restyle = false;
        var dependent = state.UsesContainerUnits || state.Rules?.HasContainerRules == true;
        foreach (var (element, size) in sizes)
        {
            if (state.ContainerSizes.TryGetValue(element, out var old) && old == size)
            {
                continue;
            }

            state.ContainerSizes[element] = size;
            if (dependent)
            {
                // Only the container's descendants depend on its size.
                foreach (var child in element.ChildNodes)
                {
                    if (child is Element childElement)
                    {
                        childElement.MarkSubtreeStyleDirty();
                        restyle = true;
                    }
                }
            }
        }

        foreach (var element in state.ContainerSizes.Keys.Where(e => !sizes.ContainsKey(e)).ToList())
        {
            state.ContainerSizes.Remove(element);
        }

        return restyle;
    }

    // The scope of a shadow tree: its own rules (built for the environment on first use) and the user-agent rules.
    private StyleScope ShadowScope(ShadowRoot root, StyleScope outer, StyleEnvironment environment)
    {
        var document = _documents.GetOrCreateValue(root.NodeDocument);
        document.UserAgentRules ??= new RuleSet([_userAgentSheet], environment);
        var state = _shadowRoots.GetOrCreateValue(root);
        if (state.Rules is null || state.Environment != environment)
        {
            state.Rules = new RuleSet(state.Sheets ?? [], environment) { ContainerSizes = document.ContainerSizes };
            state.Environment = environment;
        }

        return new StyleScope(state.Rules, document.UserAgentRules, root, outer);
    }

    // The scope of the tree an element is in, outside the style traversal (inspector, keyframes).
    private StyleScope ScopeOf(Element element, RuleSet documentRules, StyleEnvironment environment)
    {
        var scope = new StyleScope(documentRules, null, null, null);
        return element.ContainingShadowRoot is { } root ? ShadowScope(root, scope, environment) : scope;
    }

    // The author rules of a shadow tree for its host and slotted elements, null without any.
    private RuleSet? ShadowRulesOf(ShadowRoot root, StyleEnvironment environment)
    {
        if (!_shadowRoots.TryGetValue(root, out var state) || state.Sheets is not { Count: > 0 })
        {
            return null;
        }

        if (state.Rules is null || state.Environment != environment)
        {
            state.Rules = new RuleSet(state.Sheets, environment) { ContainerSizes = _documents.GetOrCreateValue(root.NodeDocument).ContainerSizes };
            state.Environment = environment;
        }

        return state.Rules.HasShadowRules ? state.Rules : null;
    }

    // The rules matching an element: those of its own tree (with the user-agent rules for a shadow tree), its shadow tree's
    // :host rules and its slot's ::slotted() rules.
    private List<MatchedRule> MatchRules(Element element, StyleScope scope, StyleContext context)
    {
        var matched = scope.Rules.Match(element, scope.Root?.Host);
        if (scope.UserAgent is { } userAgent)
        {
            matched.InsertRange(0, userAgent.Match(element));
        }

        if (!element.NodeDocument.HasShadowRoots)
        {
            return matched;
        }

        if (element.ShadowRoot is { } own && ShadowRulesOf(own, context.Environment) is { } hostRules)
        {
            hostRules.MatchHost(element, matched);
        }

        if (element.AssignedSlot is { } slot && slot.ContainingShadowRoot is { } slotRoot
            && ShadowRulesOf(slotRoot, context.Environment) is { } slottedRules)
        {
            slottedRules.MatchSlotted(element, slot, slotRoot.Host, matched);
        }

        if (element.ContainingShadowRoot is { } partRoot)
        {
            MatchParts(element, partRoot, scope, context, matched);
        }

        return matched;
    }

    // The ::part() rules matching an element of a shadow tree (CSS Shadow Parts 4.1): :host::part() of its own tree, then
    // the rules of each tree further out, with the part names mapped through the exportparts of each host on the way. The
    // further out a rule's tree, the more outer its cascade context: its normal declarations win over the inner trees',
    // its important ones lose.
    private void MatchParts(Element element, ShadowRoot root, StyleScope scope, StyleContext context, List<MatchedRule> matched)
    {
        var names = PartNames(element);
        if (names.Count == 0)
        {
            return;
        }

        var documentScope = scope;
        while (documentScope.Outer is { } outer)
        {
            documentScope = outer;
        }

        var host = root.Host;
        if (ShadowRulesOf(root, context.Environment) is { HasPartRules: true } own)
        {
            own.MatchPart(element, host, host, names, 0, matched);
        }

        for (var depth = 1; ; depth++)
        {
            var outerRoot = host.ContainingShadowRoot;
            var rules = outerRoot is null ? documentScope.Rules : ShadowRulesOf(outerRoot, context.Environment);
            if (rules is { HasPartRules: true })
            {
                rules.MatchPart(element, host, outerRoot?.Host, names, -depth, matched);
            }

            if (outerRoot is null)
            {
                return;
            }

            names = ForwardParts(names, host);
            if (names.Count == 0)
            {
                return;
            }

            host = outerRoot.Host;
        }
    }

    // The part names of an element as its own tree sees them: its part attribute, and the pseudo-elements its exportparts
    // attribute exposes (exportparts="::before: label").
    private static List<(PseudoElement Target, HashSet<string> Names)> PartNames(Element element)
    {
        var result = new List<(PseudoElement, HashSet<string>)>();
        if (element.Part.Count > 0)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < element.Part.Count; i++)
            {
                names.Add(element.Part[i]);
            }

            result.Add((PseudoElement.None, names));
        }

        if (element.GetAttribute("exportparts") is { } exportParts)
        {
            foreach (var (inner, outer) in PartMappings(exportParts))
            {
                if (!inner.StartsWith("::", StringComparison.Ordinal))
                {
                    continue;
                }

                PseudoElement? target = inner[2..].ToLowerInvariant() switch
                {
                    "before" => PseudoElement.Before,
                    "after" => PseudoElement.After,
                    "placeholder" => PseudoElement.Placeholder,
                    "marker" => PseudoElement.Marker,
                    "selection" => PseudoElement.Selection,
                    "backdrop" => PseudoElement.Backdrop,
                    _ => null,
                };
                if (target is { } pseudo)
                {
                    var index = result.FindIndex(r => r.Item1 == pseudo);
                    if (index < 0)
                    {
                        result.Add((pseudo, new HashSet<string>(StringComparer.Ordinal)));
                        index = result.Count - 1;
                    }

                    result[index].Item2.Add(outer);
                }
            }
        }

        return result;
    }

    // The part names one tree further out: the names the host's exportparts attribute maps the inner names to.
    private static List<(PseudoElement Target, HashSet<string> Names)> ForwardParts(List<(PseudoElement Target, HashSet<string> Names)> names, Element host)
    {
        var result = new List<(PseudoElement, HashSet<string>)>();
        if (host.GetAttribute("exportparts") is not { } exportParts)
        {
            return result;
        }

        var mappings = PartMappings(exportParts);
        foreach (var (target, inner) in names)
        {
            var outer = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (from, to) in mappings)
            {
                if (inner.Contains(from))
                {
                    outer.Add(to);
                }
            }

            if (outer.Count > 0)
            {
                result.Add((target, outer));
            }
        }

        return result;
    }

    /// <summary>
    /// The mappings of an exportparts attribute (CSS Shadow Parts 4.2): a comma-separated list of <c>name</c> (kept as it is),
    /// <c>inner: outer</c> and <c>::pseudo-element: outer</c>; an invalid entry is left out.
    /// </summary>
    internal static List<(string Inner, string Outer)> PartMappings(string value)
    {
        var result = new List<(string, string)>();
        foreach (var entry in value.Split(','))
        {
            var text = entry.Trim(' ', '\t', '\n', '\r', '\f');
            var pseudo = text.StartsWith("::", StringComparison.Ordinal);
            var colon = text.IndexOf(':', pseudo ? 2 : 0);
            var inner = (colon < 0 ? text : text[..colon]).Trim(' ', '\t', '\n', '\r', '\f');
            var outer = colon < 0 ? inner : text[(colon + 1)..].Trim(' ', '\t', '\n', '\r', '\f');
            if (pseudo ? colon < 0 || !IsPartName(inner[2..]) : !IsPartName(inner))
            {
                continue;
            }

            if (IsPartName(outer))
            {
                result.Add((inner, outer));
            }
        }

        return result;
    }

    private static bool IsPartName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > 0x7F);

    // The DOM's dirty flags are coarse (design 2.6), so the engine is conservative itself: a dirty element is recomputed
    // with its whole subtree (attribute selectors with descendant or child combinators), and every following sibling with
    // its subtree is recomputed too (sibling combinators look at preceding siblings). A changed element state (hover, focus,
    // a form control's checkedness or value) recomputes only as far as the sheets' selectors test the changed state flags:
    // the element, its subtree, its following siblings. :has() (#1234) is re-checked only on the elements whose descendants
    // changed (the ancestors of a change, which carry ChildStyleDirty), and on their children when an argument looks at
    // siblings; only where its result changed does it restyle the element, its subtree or its following siblings.
    // Along the flat tree (CSS Scoping 2.2): a host's children are its shadow root's, styled in the shadow tree's scope (its
    // children that sit in no slot are styled too, inheriting from the host, but not rendered); a slot's children are its
    // assigned nodes, styled in the host's scope.
    private void UpdateChildren(Node parentNode, ComputedStyle? parentStyle, bool forced, StyleScope scope, StyleContext context)
    {
        if (parentNode is Element { ShadowRoot: { } shadowRoot } host)
        {
            // The shadow root carries dirty flags like any parent (children inserted into it, ChildStyleDirty on the way up);
            // they are cleared here, or the next change inside the shadow tree would stop at it.
            var shadowScope = ShadowScope(shadowRoot, scope, context.Environment);
            UpdateChildList(shadowRoot.ChildNodes.GetEnumerator(), parentStyle,
                forced || (shadowRoot.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0,
                shadowScope.Rules.HasLooksAtSiblings && (shadowRoot.Flags & NodeFlags.ChildStyleDirty) != 0, shadowScope, context);
            shadowRoot.ClearStyleFlags();
            var siblingDirty = false;
            foreach (var child in host.ChildNodes)
            {
                if (child is Element { AssignedSlot: null } unslotted)
                {
                    var dirty = (unslotted.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0;
                    var hasChangedForSiblings = Update(unslotted, parentStyle, forced || siblingDirty, scope.Rules.HasLooksAtSiblings, scope, context);
                    siblingDirty |= dirty || hasChangedForSiblings;
                }
            }

            return;
        }

        if (parentNode is SlotElement { AssignedNodes.Count: > 0 } slot && scope.Outer is { } outer)
        {
            var siblingDirty = false;
            foreach (var node in slot.AssignedNodes)
            {
                if (node is Element element)
                {
                    var dirty = (element.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0;
                    var hasChangedForSiblings = Update(element, parentStyle, forced || siblingDirty, outer.Rules.HasLooksAtSiblings, outer, context);
                    siblingDirty |= dirty || hasChangedForSiblings;
                }
            }

            return;
        }

        UpdateChildList(parentNode.ChildNodes.GetEnumerator(), parentStyle, forced,
            scope.Rules.HasLooksAtSiblings && (parentNode.Flags & NodeFlags.ChildStyleDirty) != 0, scope, context);
    }

    private void UpdateChildList(ChildNodeEnumerator children, ComputedStyle? parentStyle, bool forced, bool checkHas, StyleScope scope,
        StyleContext context)
    {
        var siblingDirty = false;
        while (children.MoveNext())
        {
            if (children.Current is Element element)
            {
                var dirty = (element.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0
                    || (element.ChangedState & scope.SiblingStates) != ElementState.None;
                var hasChangedForSiblings = Update(element, parentStyle, forced || siblingDirty, checkHas, scope, context);
                siblingDirty |= dirty || hasChangedForSiblings;
            }
        }
    }

    // Returns true if a :has() result of the element changed that matters for its following siblings.
    private bool Update(Element element, ComputedStyle? parent, bool forced, bool checkHas, StyleScope scope, StyleContext context)
    {
        var flags = element.Flags;
        var changedState = element.ChangedState;
        var old = ElementStyle.Of(element);
        var has = scope.Rules.HasCompounds.Count > 0
            && (forced || checkHas || old is null || (flags & (NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0)
            ? CheckHas(element, scope.Rules)
            : HasPositions.None;
        var subtree = forced || (flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty)) != 0
            || (changedState & scope.AncestorStates) != ElementState.None
            || (changedState != ElementState.None && element.ShadowRoot is not null) || (has & HasPositions.Subtree) != 0;
        var changed = false;
        // RuleStyleDirty (#1616): the element's rules changed; its subtree follows only if its style changes.
        if (subtree || old is null || (flags & NodeFlags.RuleStyleDirty) != 0 || (changedState & scope.SubjectStates) != ElementState.None
            || (has & HasPositions.Subject) != 0)
        {
            RestyledElements++;
            TotalRestyledElements++;
            var style = Compute(element, parent, scope, context);
            if (style.Style.ContainerType != ContainerType.Normal)
            {
                context.QueryContainers?.Add(element);
            }
            else if (context.QueryContainers is { Count: > 0 } containers)
            {
                containers.Remove(element);
            }

            changed = old is null || !Equals(old.Style, style.Style) || !Equals(old.Before, style.Before) || !Equals(old.After, style.After)
                || old.Selection != style.Selection || !Equals(old.Placeholder, style.Placeholder) || !Equals(old.Backdrop, style.Backdrop)
                || !Equals(old.Marker, style.Marker);
            element.StyleData = changed ? style : old;
            if (changed)
            {
                // A changed style builds the element's boxes again (#1478); an unchanged one keeps them.
                element.MarkSelfLayoutDirty();
            }
        }

        if (subtree || changed || (flags & NodeFlags.ChildStyleDirty) != 0)
        {
            // A changed parent style can change inherited values and em-based lengths of every child.
            UpdateChildren(element, ElementStyle.Of(element)!.Style, subtree || changed, scope, context);
        }

        element.ClearStyleFlags();
        element.ClearChangedState();
        return (has & HasPositions.Siblings) != 0;
    }

    // Matches the rule set's :has() compounds against the element and returns the positions of those whose result changed
    // since the last check (none on the first check: the element is styled then anyway).
    private HasPositions CheckHas(Element element, RuleSet rules)
    {
        var compounds = rules.HasCompounds;
        var matches = new bool[compounds.Count];
        for (var i = 0; i < compounds.Count; i++)
        {
            matches[i] = SelectorMatcher.MatchesCompound(compounds[i].Compound, element);
        }

        var changed = HasPositions.None;
        if (_hasMatches.TryGetValue(element, out var previous) && previous.Rules == rules)
        {
            for (var i = 0; i < matches.Length; i++)
            {
                if (matches[i] != previous.Matches[i])
                {
                    changed |= compounds[i].Positions;
                }
            }
        }

        _hasMatches.AddOrUpdate(element, new HasMatches(rules, matches));
        return changed;
    }

    private sealed record HasMatches(RuleSet Rules, bool[] Matches);

    public IReadOnlyList<ComputedKeyframe> ResolveKeyframes(Element element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(name);
        if (!_documents.TryGetValue(element.NodeDocument, out var state) || state.Rules is not { } rules)
        {
            return [];
        }

        // Keyframes are tree-scoped: a shadow tree's own @keyframes first, then the document's.
        var scope = ScopeOf(element, rules, state.Environment);
        if (!scope.Rules.Keyframes.TryGetValue(name, out var rule) && !rules.Keyframes.TryGetValue(name, out rule))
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

        return Keyframes(element, state, scope, [.. byOffset.Select(pair => (pair.Key, pair.Value))]);
    }

    public IReadOnlyList<ComputedKeyframe> ComputeKeyframes(Element element, IReadOnlyList<(float Offset, string Declarations)> keyframes)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(keyframes);
        if (!_documents.TryGetValue(element.NodeDocument, out var state) || state.Rules is not { } rules)
        {
            return [];
        }

        var options = new CssParseOptions(element.NodeDocument.Url, CssOrigin.Author) { Mode = element.NodeDocument.Mode };
        var parsed = new List<(float, Dictionary<PropertyId, CssValue>)>(keyframes.Count);
        foreach (var (offset, text) in keyframes)
        {
            var declarations = new Dictionary<PropertyId, CssValue>();
            foreach (var declaration in _parser.ParseDeclarations(text, options).Declarations)
            {
                declarations[declaration.Property] = declaration.Value;
            }

            parsed.Add((offset, declarations));
        }

        return Keyframes(element, state, ScopeOf(element, rules, state.Environment), parsed);
    }

    public EasingFunction? ParseEasing(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Url.TryParse("about:blank", null, out var blank);
        var block = _parser.ParseDeclarations($"animation-timing-function: {text}", new CssParseOptions(blank!, CssOrigin.Author));
        return block.Declarations is [{ Value: CssList { Items: [CssEasing only] } }] ? only.Value : null;
    }

    // Each keyframe's declarations on top of the element's own style (the cascade's matched rules, style attribute and hints).
    private List<ComputedKeyframe> Keyframes(Element element, DocumentState state, StyleScope scope,
        IReadOnlyList<(float Offset, Dictionary<PropertyId, CssValue> Declarations)> keyframes)
    {
        var document = element.NodeDocument;
        var context = new StyleContext(state.Environment, document.DocumentElement is { } root ? root : null);
        var parent = element.ParentNode is Element parentElement ? ElementStyle.Of(parentElement)?.Style : null;
        var matched = MatchRules(element, scope, context);
        var styleAttribute = StyleAttributeOf(element);
        var hints = HintsOf(element, context.Environment);
        var result = new List<ComputedKeyframe>(keyframes.Count);
        foreach (var (offset, declarations) in keyframes)
        {
            EasingFunction? easing = declarations.Remove(PropertyId.AnimationTimingFunction, out var timing)
                && timing is CssList { Items: [CssEasing first, ..] } ? first.Value : null;
            var style = ComputeWithVariables(element, parent, matched, PseudoElement.None, hints, styleAttribute, context, declarations);
            result.Add(new ComputedKeyframe(offset, style, declarations.Keys.ToHashSet(), easing));
        }

        return result;
    }

    private ElementStyle Compute(Element element, ComputedStyle? parent, StyleScope scope, StyleContext context)
    {
        var matched = MatchRules(element, scope, context);
        var styleAttribute = StyleAttributeOf(element);
        var hints = HintsOf(element, context.Environment);
        var style = ComputeWithVariables(element, parent, matched, PseudoElement.None, hints, styleAttribute, context);
        return new ElementStyle(
            style,
            ComputePseudo(element, style, matched, PseudoElement.Before, context),
            ComputePseudo(element, style, matched, PseudoElement.After, context),
            ComputeSelection(element, style, matched, context),
            ComputePlaceholder(element, style, matched, context),
            ComputeBackdrop(element, style, matched, context),
            ComputeMarker(element, style, matched, context));
    }

    // ::backdrop (#1236): only of an element in the top layer; it needs no content.
    private ComputedStyle? ComputeBackdrop(Element element, ComputedStyle style, List<MatchedRule> matched, StyleContext context)
    {
        if (style.Display == Display.None || !element.NodeDocument.TopLayer.Contains(element)
            || !matched.Exists(m => m.Selector.PseudoElement == PseudoElement.Backdrop))
        {
            return null;
        }

        var computed = ComputeWithVariables(element, style, matched, PseudoElement.Backdrop, null, null, context);
        return computed.Display == Display.None ? null : computed;
    }

    // ::marker (#1237): the style of a list item's marker, its content included, when a ::marker rule matches.
    private ComputedStyle? ComputeMarker(Element element, ComputedStyle style, List<MatchedRule> matched, StyleContext context) =>
        style.Display.ListItem && matched.Exists(m => m.Selector.PseudoElement == PseudoElement.Marker)
            ? ComputeWithVariables(element, style, matched, PseudoElement.Marker, null, null, context)
            : null;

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

    // ::placeholder (#1234): only for a text control with a placeholder attribute; inherits from the control.
    private ComputedStyle? ComputePlaceholder(Element element, ComputedStyle style, List<MatchedRule> matched, StyleContext context) =>
        FormValidation.IsTextControl(element) && element.HasAttribute("placeholder")
            && matched.Exists(m => m.Selector.PseudoElement == PseudoElement.Placeholder)
            ? ComputeWithVariables(element, style, matched, PseudoElement.Placeholder, null, null, context)
            : null;

    private ComputedStyle? ComputePseudo(Element element, ComputedStyle style, List<MatchedRule> matched, PseudoElement pseudo, StyleContext context)
    {
        if (!matched.Exists(m => m.Selector.PseudoElement == pseudo) || style.Display == Display.None)
        {
            return null;
        }

        var computed = ComputeWithVariables(element, style, matched, pseudo, null, null, context);
        return computed.Content is null or { Count: 0 } || computed.Display == Display.None ? null : computed;
    }

    // Custom properties and var() (#1144): the custom properties first, then var() substituted into the cascaded values.
    // A keyframe's declarations (overlay) sit above the normal declarations (animation origin, CSS Cascade 5, 6.1).
    private ComputedStyle ComputeWithVariables(Element element, ComputedStyle? parent, List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute, StyleContext context, Dictionary<PropertyId, CssValue>? overlay = null) =>
        ComputeWithVariables(element, parent, matched, pseudo, hints, styleAttribute, context, out _, overlay);

    private ComputedStyle ComputeWithVariables(Element element, ComputedStyle? parent, List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute, StyleContext context, out Dictionary<PropertyId, CssValue> values, Dictionary<PropertyId, CssValue>? overlay = null)
    {
        var customProperties = VarSubstitution.CustomProperties(matched, pseudo, styleAttribute, (parent ?? ComputedStyle.Initial).CustomProperties);
        values = Cascade(matched, pseudo, hints, styleAttribute, out var cascadeOrder);
        foreach (var (property, value) in overlay ?? [])
        {
            values[property] = value;
            cascadeOrder[property] = int.MaxValue;
        }

        var mode = element.NodeDocument.Mode;
        VarSubstitution.Substitute(values, customProperties, (value, text) => ParseSubstitution(value, text, mode));
        var style = StyleComputer.Compute(element, parent, values, context, pseudo != PseudoElement.None, cascadeOrder);
        return ReferenceEquals(style.CustomProperties, customProperties) ? style : style with { CustomProperties = customProperties };
    }

    // CSS Cascade 5, 6.1: origin and importance, then the style attribute, cascade layers, specificity and order.
    // The winning declaration per property is the last one in this order. Presentational hints are author declarations
    // with specificity 0 before every author sheet and layer (HTML standard, 15.1), so any author rule overrides them.
    // order: the place of each winning declaration in that order, so a flow-relative property and the physical property it
    // maps to are decided by cascade order once the element's writing-mode is known (CSS Logical Properties 1, §4; #1294).
    private static Dictionary<PropertyId, CssValue> Cascade(List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints,
        DeclarationBlock? styleAttribute, out Dictionary<PropertyId, int> order)
    {
        var winners = new Dictionary<PropertyId, CssValue>();
        order = [];
        var position = 0;
        foreach (var entry in CascadeEntries(matched, pseudo, hints, styleAttribute))
        {
            winners[entry.Declaration.Property] = entry.Declaration.Value;
            order[entry.Declaration.Property] = position++;
        }

        return winners;
    }

    /// <summary>The declarations in cascade order, lowest precedence first; Source is the index in <paramref name="matched"/>.</summary>
    private static List<(int Rank, int Context, bool StyleAttribute, int Layer, Specificity Specificity, int Order, int Index, int Source, Declaration Declaration)> CascadeEntries(
        List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? hints, DeclarationBlock? styleAttribute)
    {
        var entries = new List<(int Rank, int Context, bool StyleAttribute, int Layer, Specificity Specificity, int Order, int Index, int Source, Declaration Declaration)>();
        for (var source = 0; source < matched.Count; source++)
        {
            var rule = matched[source];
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
                // The cascade context (Cascade 5, 6.1): normal declarations of the outer context win, important ones of the inner.
                var context = important ? rule.Context : -rule.Context;
                entries.Add((Rank(rule.Origin, important), context, false, layer, rule.Selector.Specificity, rule.Order, i, source, declarations[i]));
            }
        }

        if (hints is not null)
        {
            var declarations = hints.Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                entries.Add((Rank(CssOrigin.Author, important: false), 0, false, int.MinValue, default, -1, i, HintsSource, declarations[i]));
            }
        }

        if (styleAttribute is not null)
        {
            var declarations = styleAttribute.Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                entries.Add((Rank(CssOrigin.Author, declarations[i].Important), 0, true, 0, default, int.MaxValue, i, StyleAttributeSource, declarations[i]));
            }
        }

        entries.Sort((a, b) =>
        {
            var result = a.Rank.CompareTo(b.Rank);
            if (result == 0)
            {
                result = a.Context.CompareTo(b.Context);
            }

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

        return entries;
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

        /// <summary>The user-agent sheet's rules alone, for the elements of shadow trees (built on first use).</summary>
        public RuleSet? UserAgentRules { get; set; }

        public StyleEnvironment Environment { get; set; }

        public bool Updated { get; set; }

        public Func<Element, string, bool>? StyleAttributeFilter { get; set; }

        // Container queries (#1242): the query containers, their sizes from the last layout, and whether a container query
        // unit was resolved since the sheets or the environment changed.
        public HashSet<Element> QueryContainers { get; } = [];

        public Dictionary<Element, Size> ContainerSizes { get; set; } = [];

        public bool UsesContainerUnits { get; set; }
    }
}

internal readonly record struct MatchedRule(ComplexSelector Selector, DeclarationBlock Declarations, CssOrigin Origin, int Order, CascadeLayer Layer)
{
    /// <summary>The rule and sheet the selector came from, for the inspector.</summary>
    public StyleRule? Rule { get; init; }

    /// <summary>
    /// The rule's cascade context (CSS Cascade 5, 6.1): 0 for the element's own tree, 1 for its shadow tree's :host rules and
    /// its slot's ::slotted() rules. Normal declarations of the outer context win, important ones of the inner.
    /// </summary>
    public int Context { get; init; }

    /// <summary>The sheet and @container rules the rule sits in, shared by all rules of one sheet and container context.</summary>
    public RuleSource? Source { get; init; }

    public StyleSheet? Sheet => Source?.Sheet;

    /// <summary>The @container rules the rule sits in (#1242), outermost first; null outside any.</summary>
    public IReadOnlyList<ContainerRule>? Containers => Source?.Containers;
}

/// <summary>
/// Where rules come from: their sheet and the @container rules around them. One object per sheet and container context
/// keeps <see cref="MatchedRule"/> as small as before container queries.
/// </summary>
internal sealed record RuleSource(StyleSheet Sheet, IReadOnlyList<ContainerRule>? Containers);

internal sealed record StyleContext(StyleEnvironment Environment, Element? Root)
{
    /// <summary>The content-box sizes of the query containers from the last layout (#1242); null before the first.</summary>
    public IReadOnlyDictionary<Element, Size>? ContainerSizes { get; init; }

    /// <summary>The query containers of the document, kept up to date as elements are restyled; null outside UpdateStyles.</summary>
    public HashSet<Element>? QueryContainers { get; init; }

    /// <summary>
    /// Where the search for the query container of the cq units starts for the style being computed: the element's parent,
    /// or for a pseudo-element its element. Set by StyleComputer.Compute for each style.
    /// </summary>
    public Element? ContainerQueryStart { get; set; }

    /// <summary>Set when a container query unit was resolved, so a container's new size restyles its subtree.</summary>
    public bool UsesContainerUnits { get; set; }
}

/// <summary>
/// The rules of one tree in the style traversal: the document's (user-agent and author rules in one set) or a shadow tree's
/// (its author rules, plus the user-agent rules), with the scope of the host's tree around it.
/// </summary>
internal sealed record StyleScope(RuleSet Rules, RuleSet? UserAgent, ShadowRoot? Root, StyleScope? Outer)
{
    public ElementState SubjectStates => Rules.SubjectStates | Rules.PartStates | (UserAgent?.SubjectStates ?? ElementState.None) | OuterPartStates;

    // The states the ::part() rules of the trees further out test on the elements of this one (#1306).
    private ElementState OuterPartStates => Outer is { } outer ? outer.Rules.PartStates | outer.OuterPartStates : ElementState.None;

    public ElementState AncestorStates => Rules.AncestorStates | (UserAgent?.AncestorStates ?? ElementState.None);

    public ElementState SiblingStates => Rules.SiblingStates | (UserAgent?.SiblingStates ?? ElementState.None);
}

/// <summary>The style sheets of one shadow root and their rules for the last environment.</summary>
internal sealed class ShadowState
{
    public IReadOnlyList<StyleSheet>? Sheets { get; set; }

    public RuleSet? Rules { get; set; }

    public StyleEnvironment Environment { get; set; }
}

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
