using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Maps an AngleSharp selector to the own selector model through <see cref="ISelectorVisitor"/>.
/// Returns null for selectors the own model cannot express (unknown pseudo-classes or pseudo-elements,
/// namespace prefixes other than <c>*</c> and none), which drops the rule, as the selector grammar says. The selectors
/// AngleSharp cannot keep arrive as classes of <see cref="SelectorEncoding"/> and are parsed here (#1234).
/// </summary>
internal static class SelectorMapper
{
    // The selector parser of the style sheet parser's CSS configuration: only that one knows :modal, :popover-open and
    // ::backdrop (#1236).
    private static readonly ICssSelectorParser Parser = global::AngleSharp.BrowsingContext
        .New(global::AngleSharp.CssConfigurationExtensions.WithCss(global::AngleSharp.Configuration.Default))
        .GetService<ICssSelectorParser>()!;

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
        var selector = Parser.ParseSelector(SelectorEncoding.EncodeSelector(text));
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

    // ::slotted() and ::part() may only end the selector: the argument of ::slotted() moves from the last compound to
    // ComplexSelector.Slotted, the names of ::part() and the pseudo-classes after it to ComplexSelector.Part. Elsewhere, both
    // in one selector or anything but pseudo-classes after ::part(), the selector is invalid (null).
    private static ComplexSelector? ToComplex(List<CompoundNode> compounds, List<Combinator> combinators)
    {
        var pseudoElement = compounds[^1].PseudoElement;
        SelectorList? slotted = null;
        PartSelector? part = null;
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

            var partIndex = -1;
            for (var s = 0; s < simple.Count; s++)
            {
                if (simple[s] is PartPlaceholder)
                {
                    if (partIndex >= 0 || i != compounds.Count - 1)
                    {
                        return null;
                    }

                    partIndex = s;
                }
            }

            if (partIndex >= 0)
            {
                var after = new List<PseudoClassSelector>();
                for (var s = partIndex + 1; s < simple.Count; s++)
                {
                    if (simple[s] is not PseudoClassSelector pseudo)
                    {
                        return null;
                    }

                    after.Add(pseudo);
                }

                part = new PartSelector(((PartPlaceholder)simple[partIndex]).Names, after);
                simple = simple.Take(partIndex).ToArray();
            }

            result[i] = new CompoundSelector(simple);
        }

        if (part is not null && slotted is not null)
        {
            return null;
        }

        return new ComplexSelector(result, combinators.ToArray())
        {
            PseudoElement = pseudoElement,
            Slotted = slotted,
            Part = part,
        };
    }

    // ::slotted(argument) between the mapper's visitor and ToComplex.
    private sealed record SlottedPlaceholder(SelectorList Argument) : SimpleSelector;

    // ::part(names) between the mapper's visitor and ToComplex; the simple selectors after it in its compound follow it.
    private sealed record PartPlaceholder(IReadOnlyList<string> Names) : SimpleSelector;

    private abstract record Node;

    private sealed record CompoundNode(IReadOnlyList<SimpleSelector> Simple, PseudoElement PseudoElement) : Node;

    private sealed record ComplexNode(ComplexSelector Selector) : Node;

    private sealed record ListNode(IReadOnlyList<ComplexSelector> Selectors) : Node;

    private sealed class Visitor : ISelectorVisitor
    {
        public Node? Result { get; private set; }

        public void Type(string name) => Result = Simple(new TypeSelector(null, name));

        public void Id(string value) => Result = Simple(new IdSelector(value));

        public void Class(string name) => Result = SelectorEncoding.Decode(name) is { } original
            ? Decoded(original)
            : Simple(new ClassSelector(name));

        // The original text of an encoded pseudo-class or pseudo-element: "::placeholder", ":user-valid", ":user-invalid",
        // ":lang(...)", ":has(...)", ":state(...)" or "::part(...)".
        private static Node? Decoded(string original)
        {
            var text = original.ToLowerInvariant();
            if (text == "::placeholder")
            {
                return new CompoundNode([], Css.PseudoElement.Placeholder);
            }

            if (text.StartsWith("::part(", StringComparison.Ordinal))
            {
                return Part(original[7..^1]);
            }

            if (text is ":autofill" or ":-webkit-autofill")
            {
                return Simple(new PseudoClassSelector(Css.PseudoClass.Autofill, null, null));
            }

            if (text is ":user-valid" or ":user-invalid")
            {
                return Simple(new PseudoClassSelector(text == ":user-valid" ? Css.PseudoClass.UserValid : Css.PseudoClass.UserInvalid, null, null));
            }

            var open = original.IndexOf('(', StringComparison.Ordinal);
            var argument = original[(open + 1)..^1];
            if (text.StartsWith(":state(", StringComparison.Ordinal))
            {
                return State(argument);
            }

            return text.StartsWith(":lang(", StringComparison.Ordinal) ? Lang(argument) : Has(argument);
        }

        // ::part(): one or more identifiers separated by whitespace, case-sensitive (CSS Shadow Parts 4.1).
        private static Node? Part(string argument)
        {
            var names = argument.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (names.Length == 0 || !names.All(IsIdentifier))
            {
                return null;
            }

            return Simple(new PartPlaceholder(names));
        }

        private static bool IsIdentifier(string name)
        {
            var start = name.StartsWith("--", StringComparison.Ordinal) ? 2 : name.StartsWith('-') ? 1 : 0;
            if (start >= name.Length || char.IsAsciiDigit(name[start]) && start < 2)
            {
                return false;
            }

            return name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > 0x7F);
        }

        // :state(): one identifier, a custom state of a custom element's CustomStateSet (CSS Selectors 4, #1307); case-sensitive.
        private static Node? State(string argument)
        {
            var state = argument.Trim().Replace("\\", string.Empty, StringComparison.Ordinal);
            return state.Length == 0 || char.IsAsciiDigit(state[0]) || state.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' || c > 0x7F))
                ? null
                : Simple(new PseudoClassSelector(Css.PseudoClass.State, null, null) { Values = [state] });
        }

        // :lang(): a comma-separated list of language ranges, identifiers or strings (Selectors 4, 7.2).
        private static Node? Lang(string argument)
        {
            var ranges = new List<string>();
            foreach (var part in SplitTopLevel(argument))
            {
                var range = part.Trim();
                if (range.Length >= 2 && range[0] is '"' or '\'' && range[^1] == range[0])
                {
                    range = range[1..^1];
                }

                range = range.Replace("\\", string.Empty, StringComparison.Ordinal);
                if (range.Length == 0 && part.Trim().Length == 0)
                {
                    return null;
                }

                ranges.Add(range);
            }

            return ranges.Count == 0 ? null : Simple(new PseudoClassSelector(Css.PseudoClass.Lang, null, null) { Values = ranges });
        }

        // :has(): a list of relative selectors (Selectors 4, 4.5), each with its leading combinator (descendant if none). The
        // list is unforgiving: one invalid relative selector drops it. No pseudo-elements and no :has() inside.
        private static Node? Has(string argument)
        {
            var selectors = new List<ComplexSelector>();
            foreach (var part in SplitTopLevel(argument))
            {
                var text = part.Trim();
                var leading = Css.Combinator.Descendant;
                if (text.Length > 0 && text[0] is '>' or '+' or '~')
                {
                    leading = text[0] switch { '>' => Css.Combinator.Child, '+' => Css.Combinator.NextSibling, _ => Css.Combinator.SubsequentSibling };
                    text = text[1..].TrimStart();
                }

                if (text.Length == 0 || Parse(text) is not { Selectors: [var selector] }
                    || selector.PseudoElement != Css.PseudoElement.None || selector.Part is not null || ContainsHas(selector))
                {
                    return null;
                }

                selectors.Add(new ComplexSelector(selector.Compounds, selector.Combinators) { Leading = leading });
            }

            return selectors.Count == 0 ? null : Simple(new PseudoClassSelector(Css.PseudoClass.Has, null, new SelectorList(selectors)));
        }

        private static bool ContainsHas(ComplexSelector selector) =>
            selector.Compounds.Any(c => c.Simple.Any(s => s is PseudoClassSelector p
                && (p.Kind == Css.PseudoClass.Has || p.Argument is { } inner && inner.Selectors.Any(ContainsHas))));

        // Splits at the commas outside parentheses, brackets and strings.
        private static List<string> SplitTopLevel(string text)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            char quote = '\0';
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quote != '\0')
                {
                    if (c == '\\')
                    {
                        i++;
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c is '(' or '[')
                {
                    depth++;
                }
                else if (c is ')' or ']')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    parts.Add(text[start..i]);
                    start = i + 1;
                }
            }

            parts.Add(text[start..]);
            return parts;
        }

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
            if (open < 0 && text.ToLowerInvariant() is "before" or "after")
            {
                // The CSS 2.1 single-colon syntax of ::before and ::after, which Selectors 4 keeps (3.6.1); AngleSharp hands
                // it in as a pseudo-class (Acid2's nose, #1483).
                PseudoElement(text);
                return;
            }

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
                    "checked" => Css.PseudoClass.Checked,
                    "indeterminate" => Css.PseudoClass.Indeterminate,
                    "default" => Css.PseudoClass.Default,
                    "disabled" => Css.PseudoClass.Disabled,
                    "enabled" => Css.PseudoClass.Enabled,
                    "required" => Css.PseudoClass.Required,
                    "optional" => Css.PseudoClass.Optional,
                    "read-only" => Css.PseudoClass.ReadOnly,
                    "read-write" => Css.PseudoClass.ReadWrite,
                    "placeholder-shown" => Css.PseudoClass.PlaceholderShown,
                    "valid" => Css.PseudoClass.Valid,
                    "invalid" => Css.PseudoClass.Invalid,
                    "in-range" => Css.PseudoClass.InRange,
                    "out-of-range" => Css.PseudoClass.OutOfRange,
                    "target" => Css.PseudoClass.Target,
                    "modal" => Css.PseudoClass.Modal,
                    "popover-open" => Css.PseudoClass.PopoverOpen,
                    "fullscreen" => Css.PseudoClass.Fullscreen,
                    "autofill" or "-webkit-autofill" => Css.PseudoClass.Autofill,
                    "host" => Css.PseudoClass.Host,
                    "defined" => Css.PseudoClass.Defined,
                    _ => Css.PseudoClass.Unknown,
                };
                Result = kind == Css.PseudoClass.Unknown ? null : Simple(new PseudoClassSelector(kind, null, null));
                return;
            }

            var name = text[..open].ToLowerInvariant();
            var argumentText = text[(open + 1)..^1];
            if (name == "dir")
            {
                // :dir(ltr) and :dir(rtl); another identifier is valid but never matches (Selectors 4, 7.1).
                var direction = argumentText.Trim().ToLowerInvariant();
                Result = direction.Length == 0 || direction.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_'))
                    ? null
                    : Simple(new PseudoClassSelector(Css.PseudoClass.Dir, null, null) { Values = [direction] });
                return;
            }

            if (name == "lang")
            {
                Result = Lang(argumentText);
                return;
            }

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
                "backdrop" => Css.PseudoElement.Backdrop,
                "marker" => Css.PseudoElement.Marker,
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
