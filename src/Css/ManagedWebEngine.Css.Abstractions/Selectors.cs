namespace ManagedWebEngine.Css;

public sealed record SelectorList(IReadOnlyList<ComplexSelector> Selectors);

/// <summary>
/// Compound selectors joined by combinators, left to right: <c>Combinators[i]</c> joins <c>Compounds[i]</c> and <c>Compounds[i + 1]</c>.
/// </summary>
public sealed record ComplexSelector(IReadOnlyList<CompoundSelector> Compounds, IReadOnlyList<Combinator> Combinators)
{
    /// <summary>Selectors Level 4 specificity, computed from the compounds and the pseudo-element.</summary>
    public Specificity Specificity
    {
        get
        {
            var specificity = SpecificityOf(Compounds);
            if (Slotted is not null)
            {
                specificity = Add(specificity, Add(new Specificity(0, 0, 1), MaxOf(Slotted)));
            }

            if (Part is not null)
            {
                // ::part() counts as a pseudo-element, the pseudo-classes after it as pseudo-classes (CSS Shadow Parts 4.1).
                specificity = Add(specificity, new Specificity(0, 0, 1));
                foreach (var pseudo in Part.PseudoClasses)
                {
                    specificity = Add(specificity, SpecificityOf(pseudo));
                }
            }

            return PseudoElement == PseudoElement.None ? specificity : specificity with { Types = specificity.Types + 1 };
        }
    }

    /// <summary>None, Before, After (design Q7), Selection (#1183), Backdrop (#1236), Placeholder (#1234), Marker (#1237); set by the parser for a trailing pseudo-element.</summary>
    public PseudoElement PseudoElement { get; init; }

    /// <summary>
    /// The leading combinator of a relative selector in the argument of :has() (#1234), which joins the :has() element (the
    /// anchor) and <c>Compounds[0]</c>: descendant for <c>:has(img)</c>, child for <c>:has(&gt; img)</c>. Null for every other selector.
    /// </summary>
    public Combinator? Leading { get; init; }

    /// <summary>
    /// The argument of <c>::slotted()</c> (CSS Scoping 3.2.2), null without: the selector then matches an element slotted
    /// into a slot the compounds match, if the element matches the argument.
    /// </summary>
    public SelectorList? Slotted { get; init; }

    /// <summary>
    /// <c>::part(ident+)</c> (CSS Shadow Parts 4.1), null without: the selector then matches an element in the shadow tree of
    /// a host the compounds match whose part names (after the <c>exportparts</c> mappings along the way) include all names.
    /// A trailing pseudo-element after it stays in <see cref="PseudoElement"/>.
    /// </summary>
    public PartSelector? Part { get; init; }

    private static Specificity SpecificityOf(IReadOnlyList<CompoundSelector> compounds)
    {
        // Index loops: the cascade asks for specificities per element, and foreach over the list interface allocates (#1618).
        var result = default(Specificity);
        for (var c = 0; c < compounds.Count; c++)
        {
            var simples = compounds[c].Simple;
            for (var i = 0; i < simples.Count; i++)
            {
                result = Add(result, simples[i] switch
                {
                    IdSelector => new Specificity(1, 0, 0),
                    ClassSelector or AttributeSelector => new Specificity(0, 1, 0),
                    TypeSelector type => type.LocalName == "*" ? default : new Specificity(0, 0, 1),
                    PseudoClassSelector pseudo => SpecificityOf(pseudo),
                    _ => default,
                });
            }
        }

        return result;
    }

    private static Specificity SpecificityOf(PseudoClassSelector pseudo) => pseudo.Kind switch
    {
        PseudoClass.Where => default,
        PseudoClass.Is or PseudoClass.Not or PseudoClass.Has => MaxOf(pseudo.Argument),
        PseudoClass.NthChild or PseudoClass.NthLastChild or PseudoClass.Host or PseudoClass.HostContext =>
            Add(new Specificity(0, 1, 0), MaxOf(pseudo.Argument)),
        _ => new Specificity(0, 1, 0),
    };

    private static Specificity MaxOf(SelectorList? list)
    {
        var max = default(Specificity);
        if (list is not null)
        {
            for (var i = 0; i < list.Selectors.Count; i++)
            {
                var specificity = list.Selectors[i].Specificity;
                if (specificity.CompareTo(max) > 0)
                {
                    max = specificity;
                }
            }
        }

        return max;
    }

    private static Specificity Add(Specificity a, Specificity b) => new(a.Ids + b.Ids, a.Classes + b.Classes, a.Types + b.Types);
}

/// <summary>
/// The names of <c>::part()</c> and the pseudo-classes after it, which test the part element itself; structural ones
/// (tree information) never match there.
/// </summary>
public sealed record PartSelector(IReadOnlyList<string> Names, IReadOnlyList<PseudoClassSelector> PseudoClasses);

public sealed record CompoundSelector(IReadOnlyList<SimpleSelector> Simple);

public enum Combinator : byte { Descendant, Child, NextSibling, SubsequentSibling }

public abstract record SimpleSelector;

/// <summary>LocalName "*" is the universal selector; NamespaceUri null means any namespace.</summary>
public sealed record TypeSelector(string? NamespaceUri, string LocalName) : SimpleSelector;

public sealed record IdSelector(string Id) : SimpleSelector;

public sealed record ClassSelector(string ClassName) : SimpleSelector;

public sealed record AttributeSelector(string LocalName, AttributeMatch Match, string? Value, bool CaseInsensitive) : SimpleSelector;

/// <summary>
/// :not(), :is(), :where(), :has() (relative selectors, see <see cref="ComplexSelector.Leading"/>) and :nth-child(an+b of S)
/// carry their argument; :lang() and :dir() carry their identifiers in <see cref="Values"/>.
/// </summary>
public sealed record PseudoClassSelector(PseudoClass Kind, NthPattern? Nth, SelectorList? Argument) : SimpleSelector
{
    /// <summary>
    /// The language ranges of :lang() (unquoted, as written), the direction of :dir() (ltr, rtl) or the custom state of
    /// :state(); null for the others.
    /// </summary>
    public IReadOnlyList<string>? Values { get; init; }
}

public enum AttributeMatch : byte { Exists, Equals, Includes, DashMatch, Prefix, Suffix, Substring }

public enum PseudoClass : byte
{
    Root, Empty, FirstChild, LastChild, OnlyChild, FirstOfType, LastOfType, OnlyOfType,
    NthChild, NthLastChild, NthOfType, NthLastOfType, Not, Is, Where, Link, AnyLink, Visited, Hover, Active, Focus,
    FocusVisible, FocusWithin, Modal, PopoverOpen, Fullscreen, Defined,

    /// <summary><c>:host</c> and <c>:host(compound)</c> (CSS Scoping 3.2.1): the shadow host, from its shadow tree's rules.</summary>
    Host,

    /// <summary><c>:host-context(compound)</c>: the shadow host, if it or a shadow-including ancestor matches the argument.</summary>
    HostContext,

    Unknown,

    // #1234: form states, :target, :lang(), :dir() and :has().
    Checked, Indeterminate, Default, Disabled, Enabled, Required, Optional, ReadOnly, ReadWrite, PlaceholderShown, Valid,
    Invalid, InRange, OutOfRange, UserValid, UserInvalid, Target, Lang, Dir, Has,

    /// <summary><c>:state(ident)</c> (#1307): a custom state in the custom element's CustomStateSet; the state is in <see cref="PseudoClassSelector.Values"/>.</summary>
    State,

    /// <summary><c>:autofill</c> and <c>:-webkit-autofill</c> (#1392): a field the host filled, until the person edits it.</summary>
    Autofill,
}

/// <summary>an+b.</summary>
public readonly record struct NthPattern(int A, int B);

public readonly record struct Specificity(int Ids, int Classes, int Types) : IComparable<Specificity>
{
    public int CompareTo(Specificity other)
    {
        var result = Ids.CompareTo(other.Ids);
        if (result == 0)
        {
            result = Classes.CompareTo(other.Classes);
        }

        return result == 0 ? Types.CompareTo(other.Types) : result;
    }
}

public enum PseudoElement : byte { None, Before, After, Selection, Backdrop, Unknown, Placeholder, Marker }

/// <summary>Empty = all.</summary>
public sealed record MediaQueryList(IReadOnlyList<MediaQuery> Queries);

public sealed record MediaQuery(bool Not, string MediaType, IReadOnlyList<MediaFeature> Features);

/// <summary>
/// width, height, aspect-ratio, resolution (each also with min-/max-), orientation, prefers-color-scheme,
/// prefers-reduced-motion, hover, pointer, any-hover, any-pointer. A range <c>(400px &lt;= width &lt;= 800px)</c> is two
/// features of one query. Values: <see cref="CssLength"/>, <see cref="CssNumber"/>, <see cref="CssRatio"/>,
/// <see cref="CssResolution"/>, <see cref="CssKeyword"/> (light, dark, landscape, portrait) or <see cref="CssCustomIdent"/>
/// (other identifiers such as hover, fine, no-preference, lower case).
/// </summary>
public sealed record MediaFeature(string Name, MediaComparison Comparison, CssValue? Value);

/// <summary>A media query ratio such as 16/9.</summary>
public sealed record CssRatio(float Numerator, float Denominator) : CssValue;

/// <summary>A media query resolution in dots per CSS px (2dppx, 2x and 192dpi are all 2).</summary>
public sealed record CssResolution(float Dppx) : CssValue;

/// <summary>
/// How a media feature compares. <c>(min-width: 10px)</c> is Name "min-width" with Equal, as written;
/// the range syntax <c>(width &gt;= 10px)</c> uses the comparison operators. Boolean: <c>(color)</c> without a value.
/// </summary>
public enum MediaComparison : byte { Boolean, Equal, LessThan, LessThanOrEqual, GreaterThan, GreaterThanOrEqual }
