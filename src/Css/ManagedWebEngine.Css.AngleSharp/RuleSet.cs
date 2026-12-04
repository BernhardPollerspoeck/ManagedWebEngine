using ManagedWebEngine.Primitives;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The style rules that apply in one environment (@media evaluated), hashed by the id, class or tag of their rightmost
/// compound so an element is only matched against candidate rules (design 4.3.2).
/// </summary>
internal sealed class RuleSet
{
    private readonly Dictionary<string, List<MatchedRule>> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MatchedRule>> _byClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MatchedRule>> _byTag = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MatchedRule> _universal = [];

    /// <summary>The @keyframes rules by name (case-sensitive); the last one of a name wins (CSS Animations 1, §3).</summary>
    public Dictionary<string, KeyframesRule> Keyframes { get; } = new(StringComparer.Ordinal);

    private readonly StyleEnvironment _environment;

    public RuleSet(IReadOnlyList<StyleSheet> sheets, StyleEnvironment environment)
    {
        _environment = environment;
        var order = 0;
        var unlayered = new CascadeLayer();
        foreach (var sheet in sheets)
        {
            Add(sheet, sheet.Rules, sheet.Origin, environment, unlayered, null, ref order);
        }

        var rank = 0;
        unlayered.AssignRanks(ref rank);
    }

    /// <summary>Some rule sits in a @container rule (#1242): a container's new size restyles its subtree.</summary>
    public bool HasContainerRules { get; private set; }

    /// <summary>The content-box sizes of the query containers from the last layout, which @container rules are evaluated against.</summary>
    public IReadOnlyDictionary<Element, Size>? ContainerSizes { get; init; }

    /// <summary>Some selector tests a dynamic state (:hover, :focus, ...) on the element it styles.</summary>
    public bool StateInSubject => SubjectStates != ElementState.None;

    /// <summary>The state flags some selector tests on the element it styles (a change of another flag needs no restyle).</summary>
    public ElementState SubjectStates { get; private set; }

    /// <summary>The state flags some selector tests on an ancestor.</summary>
    public ElementState AncestorStates { get; private set; }

    /// <summary>The state flags some selector tests on a preceding sibling.</summary>
    public ElementState SiblingStates { get; private set; }

    /// <summary>Some selector tests a dynamic state on an ancestor: a state change restyles the element's subtree.</summary>
    public bool StateInAncestor => AncestorStates != ElementState.None;

    /// <summary>Some selector tests a dynamic state on a preceding sibling: a state change restyles the following siblings.</summary>
    public bool StateInSibling => SiblingStates != ElementState.None;

    public List<MatchedRule> Match(Element element)
    {
        var result = new List<MatchedRule>();
        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        if (element.Id is { } id)
        {
            AddMatches(Lookup(_byId, id, quirks), element, result, this);
        }

        var classes = element.ClassList;
        for (var i = 0; i < classes.Count; i++)
        {
            AddMatches(Lookup(_byClass, classes[i], quirks), element, result, this);
        }

        AddMatches(_byTag.GetValueOrDefault(element.LocalName), element, result, this);
        AddMatches(_universal, element, result, this);

        // A rule can be found twice (two classes of one element); keep it once.
        return result.Count < 2 ? result : result.Distinct().ToList();
    }

    // Quirks mode matches ids and classes case-insensitively (Selectors 4, 6.6 and 6.7), so the lookup must too.
    private static List<MatchedRule>? Lookup(Dictionary<string, List<MatchedRule>> map, string key, bool quirks)
    {
        if (!quirks)
        {
            return map.GetValueOrDefault(key);
        }

        return map.Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Value).ToList();
    }

    private static void AddMatches(List<MatchedRule>? candidates, Element element, List<MatchedRule> result, RuleSet set)
    {
        if (candidates is null)
        {
            return;
        }

        foreach (var candidate in candidates)
        {
            if (SelectorMatcher.Matches(candidate.Selector, element)
                && (candidate.Containers is null || ContainerEvaluator.Matches(candidate.Containers, element, set.ContainerSizes, set._environment)))
            {
                result.Add(candidate);
            }
        }
    }

    private void Add(StyleSheet sheet, IReadOnlyList<CssRule> rules, CssOrigin origin, StyleEnvironment environment, CascadeLayer layer,
        IReadOnlyList<ContainerRule>? containers, ref int order)
    {
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case StyleRule style:
                    foreach (var selector in style.Selectors.Selectors)
                    {
                        Index(new MatchedRule(selector, style.Declarations, origin, order, layer) { Rule = style, Sheet = sheet, Containers = containers });
                    }

                    order++;
                    break;
                case MediaRule media when MediaEvaluator.Matches(media.Media, environment):
                    Add(sheet, media.Rules, origin, environment, layer, containers, ref order);
                    break;
                case KeyframesRule keyframes:
                    Keyframes[keyframes.Name] = keyframes;
                    break;
                case SupportsRule { Supported: true } supports:
                    Add(sheet, supports.Rules, origin, environment, layer, containers, ref order);
                    break;
                case LayerBlockRule block:
                    Add(sheet, block.Rules, origin, environment, block.Name is null ? layer.AddAnonymous() : layer.Find(block.Name), containers, ref order);
                    break;
                case ContainerRule container:
                    HasContainerRules = true;
                    Add(sheet, container.Rules, origin, environment, layer, containers is null ? [container] : [.. containers, container], ref order);
                    break;
                case LayerStatementRule statement:
                    foreach (var name in statement.Names)
                    {
                        layer.Find(name);
                    }

                    break;
            }
        }
    }

    private void Index(MatchedRule rule)
    {
        NoteStates(rule.Selector);
        var rightmost = rule.Selector.Compounds[^1].Simple;
        foreach (var simple in rightmost)
        {
            if (simple is IdSelector id)
            {
                Bucket(_byId, id.Id).Add(rule);
                return;
            }
        }

        foreach (var simple in rightmost)
        {
            if (simple is ClassSelector @class)
            {
                Bucket(_byClass, @class.ClassName).Add(rule);
                return;
            }
        }

        foreach (var simple in rightmost)
        {
            if (simple is TypeSelector { LocalName: not "*" } type)
            {
                Bucket(_byTag, type.LocalName).Add(rule);
                return;
            }
        }

        _universal.Add(rule);
    }

    // Where a selector tests a dynamic state decides what a state change restyles (design 2.6: the DOM only flags the
    // element). A state in a compound left of a combinator affects the elements right of it: descendants for child and
    // descendant combinators, following siblings for sibling combinators. :not(), :is() and :where() count as the compound
    // they sit in; a state deeper inside their argument counts for every position.
    private void NoteStates(ComplexSelector selector)
    {
        var last = selector.Compounds.Count - 1;
        for (var i = 0; i <= last; i++)
        {
            var (inCompound, nested) = StatesIn(selector.Compounds[i]);
            if (nested != ElementState.None)
            {
                SubjectStates |= nested;
                AncestorStates |= nested;
                SiblingStates |= nested;
            }

            if (inCompound == ElementState.None)
            {
                continue;
            }

            if (i == last)
            {
                SubjectStates |= inCompound;
            }

            for (var c = i; c < last; c++)
            {
                if (selector.Combinators[c] is Combinator.Child or Combinator.Descendant)
                {
                    AncestorStates |= inCompound;
                }
                else
                {
                    SiblingStates |= inCompound;
                }
            }
        }
    }

    // InCompound: the state flags the compound tests itself or in the subject of a selector argument. Nested: the state flags
    // an argument tests left of a combinator.
    private static (ElementState InCompound, ElementState Nested) StatesIn(CompoundSelector compound)
    {
        var inCompound = ElementState.None;
        var nested = ElementState.None;
        foreach (var simple in compound.Simple)
        {
            if (simple is not PseudoClassSelector pseudo)
            {
                continue;
            }

            inCompound |= pseudo.Kind switch
            {
                PseudoClass.Hover => ElementState.Hover,
                PseudoClass.Active => ElementState.Active,
                PseudoClass.Focus => ElementState.Focus,
                PseudoClass.FocusVisible => ElementState.FocusVisible,
                PseudoClass.FocusWithin => ElementState.FocusWithin,
                _ => ElementState.None,
            };
            if (pseudo.Argument is { } argument)
            {
                foreach (var inner in argument.Selectors)
                {
                    for (var i = 0; i < inner.Compounds.Count; i++)
                    {
                        var (innerState, innerNested) = StatesIn(inner.Compounds[i]);
                        nested |= innerNested;
                        if (i == inner.Compounds.Count - 1)
                        {
                            inCompound |= innerState;
                        }
                        else
                        {
                            nested |= innerState;
                        }
                    }
                }
            }
        }

        return (inCompound, nested);
    }

    private static List<MatchedRule> Bucket(Dictionary<string, List<MatchedRule>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }

        return list;
    }
}

/// <summary>
/// A cascade layer (CSS Cascade 5, 6.4) with its sub-layers in the order they were first declared. The rules outside every
/// layer belong to the root. Rank orders the layers for normal declarations: sub-layers before the rules directly in their
/// parent layer, so the root (unlayered) ranks last; important declarations use the reverse order.
/// </summary>
internal sealed class CascadeLayer
{
    private readonly List<(string? Name, CascadeLayer Layer)> _children = [];

    public int Rank { get; private set; }

    /// <summary>The named (dotted for nested) layer below this one, declared now if it is new.</summary>
    public CascadeLayer Find(string dottedName)
    {
        var layer = this;
        foreach (var name in dottedName.Split('.', StringSplitOptions.TrimEntries))
        {
            var index = layer._children.FindIndex(c => c.Name == name);
            if (index < 0)
            {
                layer._children.Add((name, new CascadeLayer()));
                index = layer._children.Count - 1;
            }

            layer = layer._children[index].Layer;
        }

        return layer;
    }

    /// <summary>A new anonymous layer below this one; it can never be found again.</summary>
    public CascadeLayer AddAnonymous()
    {
        var layer = new CascadeLayer();
        _children.Add((null, layer));
        return layer;
    }

    public void AssignRanks(ref int rank)
    {
        foreach (var (_, child) in _children)
        {
            child.AssignRanks(ref rank);
        }

        Rank = rank++;
    }
}

/// <summary>
/// Media Queries 4: media types all/screen, not/only, comma lists; width, height, aspect-ratio and resolution with
/// min-/max- and ranges; orientation; prefers-color-scheme; prefers-reduced-motion (no-preference); hover, any-hover
/// (hover); pointer, any-pointer (fine).
/// </summary>
internal static class MediaEvaluator
{
    public static bool Matches(MediaQueryList list, StyleEnvironment environment)
    {
        if (list.Queries.Count == 0)
        {
            return true;
        }

        foreach (var query in list.Queries)
        {
            var type = query.MediaType is "all" or "screen";
            var matches = type && query.Features.All(f => Matches(f, environment));
            if (matches != query.Not)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Matches(MediaFeature feature, StyleEnvironment environment)
    {
        var name = feature.Name;
        var comparison = feature.Comparison;
        if (name.StartsWith("min-", StringComparison.Ordinal))
        {
            name = name[4..];
            comparison = MediaComparison.GreaterThanOrEqual;
        }
        else if (name.StartsWith("max-", StringComparison.Ordinal))
        {
            name = name[4..];
            comparison = MediaComparison.LessThanOrEqual;
        }

        var viewport = environment.ViewportCssPx;
        switch (name)
        {
            case "width" or "height":
                var actual = name == "width" ? viewport.Width : viewport.Height;
                return comparison == MediaComparison.Boolean
                    ? actual > 0
                    : feature.Value is CssLength length && ToPx(length, environment) is { } expected && Compare(actual, comparison, expected);
            case "aspect-ratio":
                var ratio = viewport.Height > 0 ? viewport.Width / viewport.Height : float.PositiveInfinity;
                return comparison == MediaComparison.Boolean
                    ? viewport.Width > 0
                    : Ratio(feature.Value) is { } expectedRatio && Compare(ratio, comparison, expectedRatio);
            case "resolution":
                return comparison == MediaComparison.Boolean
                    ? environment.DevicePixelRatio > 0
                    : feature.Value is CssResolution resolution && Compare(environment.DevicePixelRatio, comparison, resolution.Dppx);
            case "orientation":
                var portrait = viewport.Height >= viewport.Width;
                return feature.Value is CssKeyword { Value: var orientation } && orientation == (portrait ? Keyword.Portrait : Keyword.Landscape);
            case "prefers-color-scheme":
                return feature.Value is CssKeyword { Value: var scheme }
                    ? scheme == (environment.PreferredColorScheme == ColorScheme.Dark ? Keyword.Dark : Keyword.Light)
                    : comparison == MediaComparison.Boolean;

            // The engine has no motion preference, and assumes a mouse: a pointer that is fine and can hover.
            // A boolean test is true unless the value is the feature's "none" value (Media Queries 4, 2.4).
            case "prefers-reduced-motion":
                return comparison != MediaComparison.Boolean && Ident(feature.Value) == "no-preference";
            case "hover" or "any-hover":
                return comparison == MediaComparison.Boolean || Ident(feature.Value) == "hover";
            case "pointer" or "any-pointer":
                return comparison == MediaComparison.Boolean || Ident(feature.Value) == "fine";
            default:
                return false;
        }
    }

    private static bool Compare(float actual, MediaComparison comparison, float expected) => comparison switch
    {
        MediaComparison.Equal => actual == expected,
        MediaComparison.LessThan => actual < expected,
        MediaComparison.LessThanOrEqual => actual <= expected,
        MediaComparison.GreaterThan => actual > expected,
        _ => actual >= expected,
    };

    private static float? Ratio(CssValue? value) => value switch
    {
        CssRatio { Denominator: 0 } => float.PositiveInfinity,
        CssRatio ratio => ratio.Numerator / ratio.Denominator,
        CssNumber number => number.Value,
        _ => null,
    };

    private static string? Ident(CssValue? value) => value switch
    {
        CssCustomIdent ident => ident.Value,
        CssKeyword { Value: Keyword.None } => "none",
        _ => null,
    };

    // Relative units in media queries refer to the initial font size (Media Queries 4, 1.3).
    private static float? ToPx(CssLength length, StyleEnvironment environment) => length.Unit switch
    {
        LengthUnit.Em or LengthUnit.Rem => length.Value * environment.DefaultFontSizePx,
        LengthUnit.Vw => length.Value * environment.ViewportCssPx.Width / 100,
        LengthUnit.Vh => length.Value * environment.ViewportCssPx.Height / 100,
        _ => StyleComputer.AbsoluteToPx(length),
    };
}

/// <summary>
/// Container queries (CSS Conditional 5, 6.1, #1242): a @container rule applies to an element when its nearest ancestor
/// query container with the rule's name and a container-type that supports the queried features (block-axis features need
/// size, the inline axis inline-size or size) fulfils the condition, against the container's content-box size from the last
/// layout. Without such a container, or before its size is known, the rule does not apply. Relative lengths refer to the
/// container's font size.
/// </summary>
internal static class ContainerEvaluator
{
    public static bool Matches(IReadOnlyList<ContainerRule> rules, Element element, IReadOnlyDictionary<Element, Size>? sizes, StyleEnvironment environment)
    {
        foreach (var rule in rules)
        {
            if (!Matches(rule, element, sizes, environment))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Matches(ContainerRule rule, Element element, IReadOnlyDictionary<Element, Size>? sizes, StyleEnvironment environment)
    {
        if (rule.Condition is not { } condition)
        {
            return false;
        }

        var blockAxis = UsesBlockAxis(condition);
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ElementStyle.Of(ancestor)?.Style is not { ContainerType: not ContainerType.Normal } style
                || (blockAxis && style.ContainerType != ContainerType.Size)
                || (rule.Name is { } name && !style.ContainerName.Contains(name, StringComparer.Ordinal)))
            {
                continue;
            }

            return sizes is not null && sizes.TryGetValue(ancestor, out var size)
                && Evaluate(condition, size, style.ContainerType, style.FontSize, environment);
        }

        return false;
    }

    private static bool UsesBlockAxis(ContainerCondition condition) => condition switch
    {
        ContainerFeature { Feature.Name: var name } => Feature(name) is "height" or "block-size" or "aspect-ratio" or "orientation",
        ContainerNot not => UsesBlockAxis(not.Condition),
        ContainerAnd and => and.Conditions.Any(UsesBlockAxis),
        ContainerOr or => or.Conditions.Any(UsesBlockAxis),
        _ => false,
    };

    private static string Feature(string name) =>
        name.StartsWith("min-", StringComparison.Ordinal) || name.StartsWith("max-", StringComparison.Ordinal) ? name[4..] : name;

    private static bool Evaluate(ContainerCondition condition, Size size, ContainerType type, float fontSize, StyleEnvironment environment) => condition switch
    {
        ContainerFeature feature => Evaluate(feature.Feature, size, type, fontSize, environment),
        ContainerNot not => !Evaluate(not.Condition, size, type, fontSize, environment),
        ContainerAnd and => and.Conditions.All(c => Evaluate(c, size, type, fontSize, environment)),
        ContainerOr or => or.Conditions.Any(c => Evaluate(c, size, type, fontSize, environment)),
        _ => false,
    };

    private static bool Evaluate(MediaFeature feature, Size size, ContainerType type, float fontSize, StyleEnvironment environment)
    {
        var name = feature.Name;
        var comparison = feature.Comparison;
        if (name.StartsWith("min-", StringComparison.Ordinal))
        {
            name = name[4..];
            comparison = MediaComparison.GreaterThanOrEqual;
        }
        else if (name.StartsWith("max-", StringComparison.Ordinal))
        {
            name = name[4..];
            comparison = MediaComparison.LessThanOrEqual;
        }

        switch (name)
        {
            case "width" or "inline-size" or "height" or "block-size":
                var actual = name is "width" or "inline-size" ? size.Width : size.Height;
                return comparison == MediaComparison.Boolean
                    ? actual > 0
                    : feature.Value is CssLength length && ToPx(length, fontSize, environment) is { } expected && Compare(actual, comparison, expected);
            case "aspect-ratio" when type == ContainerType.Size:
                var ratio = size.Height > 0 ? size.Width / size.Height : float.PositiveInfinity;
                var expectedRatio = feature.Value switch
                {
                    CssRatio { Denominator: 0 } => float.PositiveInfinity,
                    CssRatio r => r.Numerator / r.Denominator,
                    CssNumber n => n.Value,
                    _ => (float?)null,
                };
                return comparison == MediaComparison.Boolean ? size.Width > 0 : expectedRatio is { } e && Compare(ratio, comparison, e);
            case "orientation" when type == ContainerType.Size:
                var portrait = size.Height >= size.Width;
                return feature.Value is CssKeyword { Value: var orientation } && orientation == (portrait ? Keyword.Portrait : Keyword.Landscape);
            default:
                return false;
        }
    }

    private static bool Compare(float actual, MediaComparison comparison, float expected) => comparison switch
    {
        MediaComparison.Equal => actual == expected,
        MediaComparison.LessThan => actual < expected,
        MediaComparison.LessThanOrEqual => actual <= expected,
        MediaComparison.GreaterThan => actual > expected,
        _ => actual >= expected,
    };

    private static float? ToPx(CssLength length, float fontSize, StyleEnvironment environment) => length.Unit switch
    {
        LengthUnit.Em => length.Value * fontSize,
        LengthUnit.Rem => length.Value * environment.DefaultFontSizePx,
        LengthUnit.Ex or LengthUnit.Ch => length.Value * fontSize / 2,
        LengthUnit.Vw => length.Value * environment.ViewportCssPx.Width / 100,
        LengthUnit.Vh => length.Value * environment.ViewportCssPx.Height / 100,
        _ => StyleComputer.AbsoluteToPx(length),
    };
}
