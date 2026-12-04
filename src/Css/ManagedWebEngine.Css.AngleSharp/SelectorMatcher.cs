using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Matches the own selector model against the own DOM, right to left (design 4.3.2: selector matching runs on our DOM,
/// AngleSharp's matcher only works on its own elements). The dynamic pseudo-classes :hover, :active, :focus,
/// :focus-visible and :focus-within match <see cref="Element.State"/>, which Core sets from input; :link matches every
/// a/area/link with href, as nothing is ever visited.
/// </summary>
internal static class SelectorMatcher
{
    /// <summary>
    /// Matches <paramref name="selector"/> against <paramref name="element"/>. <paramref name="scopeHost"/> is the shadow
    /// host when the selector comes from that host's shadow tree (CSS Scoping 3.2): then :host matches the host, which is
    /// featureless otherwise, and combinators reach it from the shadow tree's top elements. A ::slotted() selector never
    /// matches here (see <see cref="MatchesSlotted"/>).
    /// </summary>
    public static bool Matches(ComplexSelector selector, Element element, Element? scopeHost = null) =>
        selector.Slotted is null && MatchesFrom(selector, selector.Compounds.Count - 1, element, scopeHost);

    /// <summary>
    /// A ::slotted() selector of the shadow tree of <paramref name="scopeHost"/>: <paramref name="element"/> matches the
    /// argument and its <paramref name="slot"/> matches the compounds.
    /// </summary>
    public static bool MatchesSlotted(ComplexSelector selector, Element element, SlotElement slot, Element scopeHost) =>
        selector.Slotted is { } argument && MatchesAny(argument, element)
        && MatchesFrom(selector, selector.Compounds.Count - 1, slot, scopeHost);

    public static bool MatchesAny(SelectorList list, Element element, Element? scopeHost = null)
    {
        foreach (var selector in list.Selectors)
        {
            if (Matches(selector, element, scopeHost))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesFrom(ComplexSelector selector, int index, Element element, Element? scopeHost)
    {
        if (!MatchesCompound(selector.Compounds[index], element, scopeHost))
        {
            return false;
        }

        if (index == 0)
        {
            return true;
        }

        if (element == scopeHost)
        {
            // Nothing of the shadow tree is above or beside its host.
            return false;
        }

        switch (selector.Combinators[index - 1])
        {
            case Combinator.Child:
                return ParentOf(element, scopeHost) is { } parent && MatchesFrom(selector, index - 1, parent, scopeHost);
            case Combinator.Descendant:
                for (var ancestor = ParentOf(element, scopeHost); ancestor is not null; ancestor = ParentOf(ancestor, scopeHost))
                {
                    if (MatchesFrom(selector, index - 1, ancestor, scopeHost))
                    {
                        return true;
                    }
                }

                return false;
            case Combinator.NextSibling:
                return element.PreviousElementSibling is { } previous && MatchesFrom(selector, index - 1, previous, scopeHost);
            default:
                for (var sibling = element.PreviousElementSibling; sibling is not null; sibling = sibling.PreviousElementSibling)
                {
                    if (MatchesFrom(selector, index - 1, sibling, scopeHost))
                    {
                        return true;
                    }
                }

                return false;
        }
    }

    // The parent element; for a top element of the scope's shadow tree its host, past the host nothing.
    private static Element? ParentOf(Element element, Element? scopeHost)
    {
        if (element == scopeHost)
        {
            return null;
        }

        return element.ParentElement ?? (element.ParentNode is ShadowRoot root && root.Host == scopeHost ? scopeHost : null);
    }

    private static bool MatchesCompound(CompoundSelector compound, Element element, Element? scopeHost)
    {
        if (element == scopeHost)
        {
            // The host is featureless in its shadow tree: only :host, :host() and :host-context() (and *) match it.
            var hostSelector = false;
            foreach (var simple in compound.Simple)
            {
                switch (simple)
                {
                    case PseudoClassSelector { Kind: PseudoClass.Host or PseudoClass.HostContext } pseudo:
                        if (!MatchesHost(pseudo, element))
                        {
                            return false;
                        }

                        hostSelector = true;
                        break;
                    case TypeSelector { LocalName: "*" }:
                        break;
                    default:
                        return false;
                }
            }

            return hostSelector;
        }

        foreach (var simple in compound.Simple)
        {
            if (!MatchesSimple(simple, element))
            {
                return false;
            }
        }

        return true;
    }

    // :host(compound) tests the host itself, :host-context(compound) the host and its shadow-including ancestors, both in
    // the host's own tree.
    private static bool MatchesHost(PseudoClassSelector pseudo, Element host)
    {
        if (pseudo.Argument is not { } argument)
        {
            return pseudo.Kind == PseudoClass.Host;
        }

        if (pseudo.Kind == PseudoClass.Host)
        {
            return MatchesAny(argument, host);
        }

        for (Node? node = host; node is not null; node = node.ParentNode ?? (node as ShadowRoot)?.Host)
        {
            if (node is Element element && MatchesAny(argument, element))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSimple(SimpleSelector simple, Element element) => simple switch
    {
        TypeSelector type => MatchesType(type, element),
        IdSelector id => element.Id is { } value && string.Equals(value, id.Id, Quirks(element) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
        ClassSelector @class => HasClass(element, @class.ClassName),
        AttributeSelector attribute => MatchesAttribute(attribute, element),
        PseudoClassSelector pseudo => MatchesPseudoClass(pseudo, element),
        _ => false,
    };

    private static bool MatchesType(TypeSelector type, Element element)
    {
        if (type.NamespaceUri is not null && !string.Equals(type.NamespaceUri, element.NamespaceUri, StringComparison.Ordinal))
        {
            return false;
        }

        if (type.LocalName == "*")
        {
            return true;
        }

        // HTML element names match case-insensitively; others exactly (Selectors 4, 5.1).
        return string.Equals(type.LocalName, element.LocalName, element.IsHtml ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool HasClass(Element element, string className)
    {
        if (!Quirks(element))
        {
            return element.ClassList.Contains(className);
        }

        var list = element.ClassList;
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], className, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesAttribute(AttributeSelector selector, Element element)
    {
        string? value = null;
        foreach (var attribute in element.Attributes)
        {
            if (string.Equals(attribute.LocalName, selector.LocalName, element.IsHtml ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                value = attribute.Value;
                break;
            }
        }

        if (value is null)
        {
            return false;
        }

        var expected = selector.Value ?? string.Empty;
        var comparison = selector.CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return selector.Match switch
        {
            AttributeMatch.Exists => true,
            AttributeMatch.Equals => string.Equals(value, expected, comparison),
            AttributeMatch.Includes => expected.Length > 0 && !expected.Any(char.IsWhiteSpace)
                && value.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).Any(token => string.Equals(token, expected, comparison)),
            AttributeMatch.DashMatch => string.Equals(value, expected, comparison) || value.StartsWith(expected + "-", comparison),
            AttributeMatch.Prefix => expected.Length > 0 && value.StartsWith(expected, comparison),
            AttributeMatch.Suffix => expected.Length > 0 && value.EndsWith(expected, comparison),
            AttributeMatch.Substring => expected.Length > 0 && value.Contains(expected, comparison),
            _ => false,
        };
    }

    private static bool MatchesPseudoClass(PseudoClassSelector pseudo, Element element) => pseudo.Kind switch
    {
        PseudoClass.Root => element.ParentNode is Document,
        PseudoClass.Empty => IsEmpty(element),
        PseudoClass.FirstChild => element.PreviousElementSibling is null,
        PseudoClass.LastChild => element.NextElementSibling is null,
        PseudoClass.OnlyChild => element.PreviousElementSibling is null && element.NextElementSibling is null,
        PseudoClass.FirstOfType => CountSiblings(element, backwards: true, sameType: true, null) == 1,
        PseudoClass.LastOfType => CountSiblings(element, backwards: false, sameType: true, null) == 1,
        PseudoClass.OnlyOfType => CountSiblings(element, true, true, null) == 1 && CountSiblings(element, false, true, null) == 1,
        PseudoClass.NthChild => MatchesNth(pseudo, element, backwards: true, sameType: false),
        PseudoClass.NthLastChild => MatchesNth(pseudo, element, backwards: false, sameType: false),
        PseudoClass.NthOfType => MatchesNth(pseudo, element, backwards: true, sameType: true),
        PseudoClass.NthLastOfType => MatchesNth(pseudo, element, backwards: false, sameType: true),
        PseudoClass.Not => pseudo.Argument is { } not && !MatchesAny(not, element),
        PseudoClass.Is or PseudoClass.Where => pseudo.Argument is { } list && MatchesAny(list, element),
        PseudoClass.Link or PseudoClass.AnyLink => IsLink(element),
        PseudoClass.Hover => (element.State & ElementState.Hover) != 0,
        PseudoClass.Active => (element.State & ElementState.Active) != 0,
        PseudoClass.Focus => (element.State & ElementState.Focus) != 0,
        PseudoClass.FocusVisible => (element.State & ElementState.FocusVisible) != 0,
        PseudoClass.FocusWithin => (element.State & ElementState.FocusWithin) != 0,
        _ => false,
    };

    private static bool MatchesNth(PseudoClassSelector pseudo, Element element, bool backwards, bool sameType)
    {
        if (pseudo.Nth is not { } nth || (pseudo.Argument is { } of && !MatchesAny(of, element)))
        {
            return false;
        }

        var index = CountSiblings(element, backwards, sameType, pseudo.Argument);
        if (nth.A == 0)
        {
            return index == nth.B;
        }

        var steps = index - nth.B;
        return steps % nth.A == 0 && steps / nth.A >= 0;
    }

    // The 1-based position of the element among its siblings in one direction, counting only the filtered ones.
    private static int CountSiblings(Element element, bool backwards, bool sameType, SelectorList? of)
    {
        var count = 1;
        for (var sibling = backwards ? element.PreviousElementSibling : element.NextElementSibling;
             sibling is not null;
             sibling = backwards ? sibling.PreviousElementSibling : sibling.NextElementSibling)
        {
            if (sameType && !(string.Equals(sibling.LocalName, element.LocalName, StringComparison.Ordinal)
                && string.Equals(sibling.NamespaceUri, element.NamespaceUri, StringComparison.Ordinal)))
            {
                continue;
            }

            if (of is not null && !MatchesAny(of, sibling))
            {
                continue;
            }

            count++;
        }

        return count;
    }

    private static bool IsEmpty(Element element)
    {
        foreach (var child in element.ChildNodes)
        {
            if (child is Element || (child is Text text && text.Data.Length > 0))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLink(Element element) =>
        element.IsHtml && element.LocalName is "a" or "area" or "link" && element.HasAttribute("href");

    private static bool Quirks(Element element) => element.NodeDocument.Mode == DocumentMode.Quirks;
}
