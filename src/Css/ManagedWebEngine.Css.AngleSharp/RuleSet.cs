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

    public RuleSet(IReadOnlyList<StyleSheet> sheets, StyleEnvironment environment)
    {
        var order = 0;
        foreach (var sheet in sheets)
        {
            Add(sheet.Rules, sheet.Origin, environment, ref order);
        }
    }

    /// <summary>Some selector tests a dynamic state (:hover, :focus, ...) on the element it styles.</summary>
    public bool StateInSubject { get; private set; }

    /// <summary>Some selector tests a dynamic state on an ancestor: a state change restyles the element's subtree.</summary>
    public bool StateInAncestor { get; private set; }

    /// <summary>Some selector tests a dynamic state on a preceding sibling: a state change restyles the following siblings.</summary>
    public bool StateInSibling { get; private set; }

    public List<MatchedRule> Match(Element element)
    {
        var result = new List<MatchedRule>();
        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        if (element.Id is { } id)
        {
            AddMatches(Lookup(_byId, id, quirks), element, result);
        }

        var classes = element.ClassList;
        for (var i = 0; i < classes.Count; i++)
        {
            AddMatches(Lookup(_byClass, classes[i], quirks), element, result);
        }

        AddMatches(_byTag.GetValueOrDefault(element.LocalName), element, result);
        AddMatches(_universal, element, result);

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

    private static void AddMatches(List<MatchedRule>? candidates, Element element, List<MatchedRule> result)
    {
        if (candidates is null)
        {
            return;
        }

        foreach (var candidate in candidates)
        {
            if (SelectorMatcher.Matches(candidate.Selector, element))
            {
                result.Add(candidate);
            }
        }
    }

    private void Add(IReadOnlyList<CssRule> rules, CssOrigin origin, StyleEnvironment environment, ref int order)
    {
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case StyleRule style:
                    foreach (var selector in style.Selectors.Selectors)
                    {
                        Index(new MatchedRule(selector, style.Declarations, origin, order));
                    }

                    order++;
                    break;
                case MediaRule media when MediaEvaluator.Matches(media.Media, environment):
                    Add(media.Rules, origin, environment, ref order);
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
            if (nested)
            {
                StateInSubject = StateInAncestor = StateInSibling = true;
            }

            if (!inCompound)
            {
                continue;
            }

            if (i == last)
            {
                StateInSubject = true;
            }

            for (var c = i; c < last; c++)
            {
                if (selector.Combinators[c] is Combinator.Child or Combinator.Descendant)
                {
                    StateInAncestor = true;
                }
                else
                {
                    StateInSibling = true;
                }
            }
        }
    }

    // InCompound: the compound tests a state itself or in the subject of a selector argument. Nested: an argument tests a
    // state left of a combinator.
    private static (bool InCompound, bool Nested) StatesIn(CompoundSelector compound)
    {
        var inCompound = false;
        var nested = false;
        foreach (var simple in compound.Simple)
        {
            if (simple is not PseudoClassSelector pseudo)
            {
                continue;
            }

            inCompound |= pseudo.Kind is PseudoClass.Hover or PseudoClass.Active or PseudoClass.Focus or PseudoClass.FocusVisible
                or PseudoClass.FocusWithin;
            if (pseudo.Argument is { } argument)
            {
                foreach (var inner in argument.Selectors)
                {
                    for (var i = 0; i < inner.Compounds.Count; i++)
                    {
                        var (innerState, innerNested) = StatesIn(inner.Compounds[i]);
                        nested |= innerNested || (innerState && i < inner.Compounds.Count - 1);
                        inCompound |= innerState && i == inner.Compounds.Count - 1;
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

/// <summary>Media Queries 4 for M1: media types all/screen, width/height with min-/max- and ranges, orientation, prefers-color-scheme.</summary>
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
                if (comparison == MediaComparison.Boolean)
                {
                    return actual > 0;
                }

                if (feature.Value is not CssLength length || ToPx(length, environment) is not { } expected)
                {
                    return false;
                }

                return comparison switch
                {
                    MediaComparison.Equal => actual == expected,
                    MediaComparison.LessThan => actual < expected,
                    MediaComparison.LessThanOrEqual => actual <= expected,
                    MediaComparison.GreaterThan => actual > expected,
                    _ => actual >= expected,
                };
            case "orientation":
                var portrait = viewport.Height >= viewport.Width;
                return feature.Value is CssKeyword { Value: var orientation } && orientation == (portrait ? Keyword.Portrait : Keyword.Landscape);
            case "prefers-color-scheme":
                return feature.Value is CssKeyword { Value: var scheme }
                    ? scheme == (environment.PreferredColorScheme == ColorScheme.Dark ? Keyword.Dark : Keyword.Light)
                    : comparison == MediaComparison.Boolean;
            default:
                return false;
        }
    }

    // Relative units in media queries refer to the initial font size (Media Queries 4, 1.3).
    private static float? ToPx(CssLength length, StyleEnvironment environment) => length.Unit switch
    {
        LengthUnit.Em or LengthUnit.Rem => length.Value * environment.DefaultFontSizePx,
        LengthUnit.Vw => length.Value * environment.ViewportCssPx.Width / 100,
        LengthUnit.Vh => length.Value * environment.ViewportCssPx.Height / 100,
        _ => StyleComputer.AbsoluteToPx(length),
    };
}
