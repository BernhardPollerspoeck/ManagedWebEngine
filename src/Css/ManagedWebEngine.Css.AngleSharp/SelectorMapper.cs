using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Maps an AngleSharp selector to the own selector model through <see cref="ISelectorVisitor"/>.
/// Returns null for selectors the own model cannot express (unknown pseudo-classes or pseudo-elements,
/// namespace prefixes other than <c>*</c> and none), which drops the rule, as the selector grammar says.
/// </summary>
internal static class SelectorMapper
{
    private static readonly CssSelectorParser Parser = new();

    /// <summary>
    /// The type selector the parser puts first into :is() in place of <c>::slotted(</c>: no HTML element can have this name
    /// (it starts with a hyphen), so it never stands for a real :is().
    /// </summary>
    public const string SlottedMarker = "-mwe-slotted";

    /// <summary>The selector text with the parser's marker turned back into <c>::slotted(</c>.</summary>
    public static string RestoreSlotted(string text) =>
        text.Contains(SlottedMarker, StringComparison.Ordinal)
            ? text.Replace(":is(" + SlottedMarker + ", ", "::slotted(", StringComparison.Ordinal).Replace(":is(" + SlottedMarker + ",", "::slotted(", StringComparison.Ordinal)
            : text;

    public static SelectorList? Parse(string text)
    {
        var selector = Parser.ParseSelector(text);
        return selector is null ? null : Map(selector);
    }

    public static SelectorList? Map(ISelector selector)
    {
        var node = Visit(selector);
        return node switch
        {
            ListNode list => list.Selectors.Count == 0 ? null : new SelectorList(list.Selectors),
            ComplexNode complex => new SelectorList([complex.Selector]),
            CompoundNode compound => ToComplex([compound], []) is { } single ? new SelectorList([single]) : null,
            _ => null,
        };
    }

    private static Node? Visit(ISelector selector)
    {
        var visitor = new Visitor();
        selector.Accept(visitor);
        return visitor.Result;
    }

    // ::slotted() may only end the selector: its argument moves from the last compound to ComplexSelector.Slotted. Elsewhere
    // the selector is invalid (null).
    private static ComplexSelector? ToComplex(List<CompoundNode> compounds, List<Combinator> combinators)
    {
        var pseudoElement = compounds[^1].PseudoElement;
        SelectorList? slotted = null;
        var result = new CompoundSelector[compounds.Count];
        for (var i = 0; i < compounds.Count; i++)
        {
            var simple = compounds[i].Simple;
            if (simple.OfType<SlottedPlaceholder>().FirstOrDefault() is { } placeholder)
            {
                if (i != compounds.Count - 1 || slotted is not null)
                {
                    return null;
                }

                slotted = placeholder.Argument;
                simple = simple.Where(s => s is not SlottedPlaceholder).ToArray();
            }

            result[i] = new CompoundSelector(simple);
        }

        return new ComplexSelector(result, combinators.ToArray())
        {
            PseudoElement = pseudoElement,
            Slotted = slotted,
        };
    }

    // ::slotted(argument) between the mapper's visitor and ToComplex.
    private sealed record SlottedPlaceholder(SelectorList Argument) : SimpleSelector;

    private abstract record Node;

    private sealed record CompoundNode(IReadOnlyList<SimpleSelector> Simple, PseudoElement PseudoElement) : Node;

    private sealed record ComplexNode(ComplexSelector Selector) : Node;

    private sealed record ListNode(IReadOnlyList<ComplexSelector> Selectors) : Node;

    private sealed class Visitor : ISelectorVisitor
    {
        public Node? Result { get; private set; }

        public void Type(string name) => Result = Simple(new TypeSelector(null, name));

        public void Id(string value) => Result = Simple(new IdSelector(value));

        public void Class(string name) => Result = Simple(new ClassSelector(name));

        public void Attribute(string name, string op, string? value)
        {
            AttributeMatch? match = op switch
            {
                "" => AttributeMatch.Exists,
                "=" => AttributeMatch.Equals,
                "~=" => AttributeMatch.Includes,
                "|=" => AttributeMatch.DashMatch,
                "^=" => AttributeMatch.Prefix,
                "$=" => AttributeMatch.Suffix,
                "*=" => AttributeMatch.Substring,
                _ => null,
            };
            Result = match is { } m
                ? Simple(new AttributeSelector(name, m, m == AttributeMatch.Exists ? null : value, false))
                : null;
        }

        public void PseudoClass(string text)
        {
            var open = text.IndexOf('(', StringComparison.Ordinal);
            if (open < 0)
            {
                var kind = text.ToLowerInvariant() switch
                {
                    "root" => Css.PseudoClass.Root,
                    "empty" => Css.PseudoClass.Empty,
                    "first-child" => Css.PseudoClass.FirstChild,
                    "last-child" => Css.PseudoClass.LastChild,
                    "only-child" => Css.PseudoClass.OnlyChild,
                    "first-of-type" => Css.PseudoClass.FirstOfType,
                    "last-of-type" => Css.PseudoClass.LastOfType,
                    "only-of-type" => Css.PseudoClass.OnlyOfType,
                    "link" => Css.PseudoClass.Link,
                    "any-link" => Css.PseudoClass.AnyLink,
                    "visited" => Css.PseudoClass.Visited,
                    "hover" => Css.PseudoClass.Hover,
                    "active" => Css.PseudoClass.Active,
                    "focus" => Css.PseudoClass.Focus,
                    "focus-visible" => Css.PseudoClass.FocusVisible,
                    "focus-within" => Css.PseudoClass.FocusWithin,
                    "host" => Css.PseudoClass.Host,
                    _ => Css.PseudoClass.Unknown,
                };
                Result = kind == Css.PseudoClass.Unknown ? null : Simple(new PseudoClassSelector(kind, null, null));
                return;
            }

            var name = text[..open].ToLowerInvariant();
            var argumentText = text[(open + 1)..^1];
            if (name == "is" && argumentText.TrimStart().StartsWith(SlottedMarker + ",", StringComparison.Ordinal))
            {
                // ::slotted(compound), rewritten by the parser: one compound, no combinator, no pseudo-element.
                var slotted = Parse(argumentText.TrimStart()[(SlottedMarker.Length + 1)..]);
                Result = slotted is { Selectors: [{ Compounds.Count: 1, PseudoElement: Css.PseudoElement.None }] }
                    ? Simple(new SlottedPlaceholder(slotted))
                    : null;
                return;
            }

            Css.PseudoClass? functional = name switch
            {
                "not" => Css.PseudoClass.Not,
                "is" => Css.PseudoClass.Is,
                "where" => Css.PseudoClass.Where,
                "host" => Css.PseudoClass.Host,
                "host-context" => Css.PseudoClass.HostContext,
                _ => null,
            };
            var argument = functional is null ? null : Parse(argumentText);
            if (functional is Css.PseudoClass.Host or Css.PseudoClass.HostContext
                && argument is not { Selectors: [{ Compounds.Count: 1, PseudoElement: Css.PseudoElement.None }] })
            {
                // :host() and :host-context() take one compound selector.
                argument = null;
            }

            Result = functional is { } f && argument is not null ? Simple(new PseudoClassSelector(f, null, argument)) : null;
        }

        public void PseudoElement(string name)
        {
            var kind = name.ToLowerInvariant() switch
            {
                "before" => Css.PseudoElement.Before,
                "after" => Css.PseudoElement.After,
                "selection" => Css.PseudoElement.Selection,
                _ => Css.PseudoElement.Unknown,
            };
            Result = kind == Css.PseudoElement.Unknown ? null : new CompoundNode([], kind);
        }

        public void Child(string name, int step, int offset, ISelector selector)
        {
            Css.PseudoClass? kind = name.ToLowerInvariant() switch
            {
                "nth-child" => Css.PseudoClass.NthChild,
                "nth-last-child" => Css.PseudoClass.NthLastChild,
                "nth-of-type" => Css.PseudoClass.NthOfType,
                "nth-last-of-type" => Css.PseudoClass.NthLastOfType,
                _ => null,
            };
            if (kind is null)
            {
                Result = null;
                return;
            }

            // AngleSharp hands in "*" when there is no "of S" argument.
            SelectorList? argument = null;
            if (selector is not null && selector.Text != "*")
            {
                argument = Map(selector);
                if (argument is null)
                {
                    Result = null;
                    return;
                }
            }

            Result = Simple(new PseudoClassSelector(kind.Value, new NthPattern(step, offset), argument));
        }

        public void Many(IEnumerable<ISelector> selectors)
        {
            var simple = new List<SimpleSelector>();
            var pseudoElement = Css.PseudoElement.None;
            foreach (var part in selectors)
            {
                if (pseudoElement != Css.PseudoElement.None || Visit(part) is not CompoundNode compound)
                {
                    // Nothing may follow a pseudo-element in M1, and only compounds can be joined.
                    Result = null;
                    return;
                }

                simple.AddRange(compound.Simple);
                pseudoElement = compound.PseudoElement;
            }

            Result = new CompoundNode(simple, pseudoElement);
        }

        public void Combinator(IEnumerable<ISelector> selectors, IEnumerable<string> symbols)
        {
            var parts = selectors.Select(Visit).ToList();
            var symbolList = symbols.ToList();
            var compounds = new List<CompoundNode>();
            var combinators = new List<Combinator>();
            for (var i = 0; i < parts.Count; i++)
            {
                if (parts[i] is not CompoundNode compound)
                {
                    Result = null;
                    return;
                }

                if (i > 0 && symbolList[i - 1] == "|")
                {
                    // Namespace prefix: the previous compound is the prefix, this one holds the type selector.
                    var prefix = compounds[^1];
                    compounds.RemoveAt(compounds.Count - 1);
                    if (WithNamespace(prefix, compound) is not { } namespaced)
                    {
                        Result = null;
                        return;
                    }

                    compound = namespaced;
                }
                else if (i > 0)
                {
                    Combinator? combinator = symbolList[i - 1].Trim() switch
                    {
                        "" => Css.Combinator.Descendant,
                        ">" => Css.Combinator.Child,
                        "+" => Css.Combinator.NextSibling,
                        "~" => Css.Combinator.SubsequentSibling,
                        _ => null,
                    };
                    if (combinator is null || compounds[^1].PseudoElement != Css.PseudoElement.None)
                    {
                        Result = null;
                        return;
                    }

                    combinators.Add(combinator.Value);
                }

                compounds.Add(compound);
            }

            Result = ToComplex(compounds, combinators) is { } complex ? new ComplexNode(complex) : null;
        }

        public void List(IEnumerable<ISelector> selectors)
        {
            var result = new List<ComplexSelector>();
            foreach (var part in selectors)
            {
                switch (Visit(part))
                {
                    case CompoundNode compound:
                        if (ToComplex([compound], []) is not { } single)
                        {
                            Result = null;
                            return;
                        }

                        result.Add(single);
                        break;
                    case ComplexNode complex:
                        result.Add(complex.Selector);
                        break;
                    default:
                        // One invalid selector invalidates the whole list (Selectors Level 4, 3.3).
                        Result = null;
                        return;
                }
            }

            Result = new ListNode(result);
        }

        private static CompoundNode Simple(SimpleSelector selector) => new([selector], Css.PseudoElement.None);

        private static CompoundNode? WithNamespace(CompoundNode prefix, CompoundNode compound)
        {
            // Only "*|" (any namespace) is known without @namespace rules, which M1 does not support.
            if (prefix.Simple is not [TypeSelector { LocalName: "*" }] || compound.Simple is not [TypeSelector type, ..])
            {
                return null;
            }

            return compound with { Simple = [type with { NamespaceUri = null }, .. compound.Simple.Skip(1)] };
        }
    }
}
