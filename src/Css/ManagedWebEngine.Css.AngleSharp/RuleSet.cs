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

    // The invalidation sets (#1615): what a change of a class, an id or an attribute name restyles, from the positions where
    // the selectors use it. Case-insensitive, so quirks mode's class and id matching is covered too.
    private readonly Dictionary<string, Invalidation> _classInvalidation = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Invalidation> _idInvalidation = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Invalidation> _attributeInvalidation = new(StringComparer.OrdinalIgnoreCase);

    // What a change of any other attribute restyles beyond the element: pseudo-classes such as :checked,
    // :disabled or :link depend on attributes no set names.
    private Invalidation _anyAttributeInvalidation;

    // A shadow tree's rules for its host (rightmost compound with :host or :host-context) and its ::slotted() rules: matched
    // only against the host and the slotted elements, never through the buckets.
    private readonly List<MatchedRule> _hostRules = [];
    private readonly List<MatchedRule> _slottedRules = [];

    // The ::part() rules of the set (#1306): matched only against the elements of the shadow trees of hosts in this tree.
    private readonly List<MatchedRule> _partRules = [];

    /// <summary>The @keyframes rules by name (case-sensitive); the last one of a name wins (CSS Animations 1, §3).</summary>
    public Dictionary<string, KeyframesRule> Keyframes { get; } = new(StringComparer.Ordinal);

    private readonly StyleEnvironment _environment;

    // The order the next rule gets and the unlayered layer: rules appended later (#1616) continue both.
    private int _order;
    private readonly CascadeLayer _unlayered = new();

    public RuleSet(IReadOnlyList<StyleSheet> sheets, StyleEnvironment environment)
    {
        _environment = environment;
        foreach (var sheet in sheets)
        {
            Add(new RuleSource(sheet, null), sheet.Rules, sheet.Origin, environment, _unlayered, ref _order);
        }

        var rank = 0;
        _unlayered.AssignRanks(ref rank);
    }

    /// <summary>
    /// Adds rules of <paramref name="sheet"/> after all rules of the set (#1616): a sheet appended at the end of the order, or
    /// rules appended to the last sheet. The rules must declare no layer (the layers' ranks stay as they are); they cascade
    /// in the unlayered layer, after every rule already in the set.
    /// </summary>
    public void Append(StyleSheet sheet, IReadOnlyList<CssRule> rules)
    {
        Add(new RuleSource(sheet, null), rules, sheet.Origin, _environment, _unlayered, ref _order);
        // The quirks buckets are built from the buckets on first use: built again with the new rules.
        _byIdQuirks = null;
        _byClassQuirks = null;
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

    /// <summary>
    /// The compounds with a :has() (#1234), each with the positions where its result matters. The style engine keeps, per
    /// element, which of them it matched, and re-checks them only on elements whose descendants (or siblings) changed.
    /// </summary>
    public List<HasCompound> HasCompounds { get; } = [];

    /// <summary>
    /// Some selector has a sibling combinator (+, ~), a structural pseudo-class (:nth-*, :first/last/only-*) or one the matcher
    /// derives from the element's siblings (:checked, :default, :indeterminate, :valid, :invalid, :user-valid, :user-invalid)
    /// outside :has(): an inserted or removed child can restyle the other children of its parent (#1615).
    /// </summary>
    public bool HasStructuralRules => _structuralAnyTag || _structuralTags.Count > 0;

    // The tags of the compounds with a structural pseudo-class, with :checked, :default, :indeterminate or a validity
    // pseudo-class, or right of a sibling combinator; any tag for a compound without a type selector or inside a selector
    // argument.
    private readonly HashSet<string> _structuralTags = new(StringComparer.OrdinalIgnoreCase);
    private bool _structuralAnyTag;

    /// <summary>
    /// True if an inserted or removed child of <paramref name="parent"/> restyles all its children (#1615): some structural
    /// compound can match one of them (details &gt; summary:first-of-type of the user-agent sheet only where a summary is).
    /// </summary>
    public bool IsStructuralFor(Node parent)
    {
        if (_structuralAnyTag)
        {
            return true;
        }

        if (_structuralTags.Count == 0)
        {
            return false;
        }

        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element && _structuralTags.Contains(element.LocalName))
            {
                return true;
            }
        }

        return false;
    }

    private void NoteStructural(CompoundSelector? compound)
    {
        if (TagOf(compound) is { } tag)
        {
            _structuralTags.Add(tag);
        }
        else
        {
            _structuralAnyTag = true;
        }
    }

    // The tags of the compounds whose match depends on the element's children (:empty, the validity of a form, a fieldset or a
    // select, the value of a textarea, the first legend of a disabled fieldset); any tag for a compound without a type
    // selector.
    private readonly HashSet<string> _childListTags = new(StringComparer.OrdinalIgnoreCase);
    private bool _childListAnyTag;

    /// <summary>
    /// True if an inserted or removed child of <paramref name="element"/> can change whether a selector matches the element
    /// itself (#1615): it is restyled then with its subtree.
    /// </summary>
    public bool DependsOnChildren(Element element) => _childListAnyTag || _childListTags.Contains(element.LocalName);

    private void NoteChildList(string? tag)
    {
        if (tag is null)
        {
            _childListAnyTag = true;
        }
        else
        {
            _childListTags.Add(tag);
        }
    }

    // The type selector's name of a compound; null for none, the universal one, or a compound inside a selector argument.
    private static string? TagOf(CompoundSelector? compound)
    {
        if (compound is not null)
        {
            foreach (var simple in compound.Simple)
            {
                if (simple is TypeSelector { LocalName: not "*" } type)
                {
                    return type.LocalName;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Some selector has :checked, :default, :indeterminate or a validity pseudo-class (:valid, :invalid, :user-valid,
    /// :user-invalid), which the matcher derives from other elements of a select, a form or a radio group: a child list
    /// change or an attribute change (other than class, id and style) anywhere in a select or a form restyles it with its
    /// subtree, an attribute change of a radio button the document's (a group without a form).
    /// </summary>
    public bool HasFormStructural { get; private set; }

    /// <summary>
    /// Some selector has :dir(): a child list change anywhere in an element with dir=auto (or a bdi without dir) restyles it
    /// with its subtree, as its direction comes from the text of all its descendants.
    /// </summary>
    public bool HasDir { get; private set; }

    /// <summary>Some selector of the set has :host-context(): it looks at the ancestors of the shadow host.</summary>
    public bool HasHostContext { get; private set; }

    // The attributes whose change can restyle the descendants of the element besides the selectors: presentational hints of
    // the descendants (a table's border and cellpadding for its cells, the body's link colours for its links), :lang(), :dir(),
    // :disabled (a disabled fieldset), :read-write (contenteditable) and inert.
    private static readonly HashSet<string> DescendantAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "lang", "dir", "disabled", "contenteditable", "inert", "border", "cellpadding", "link", "vlink", "alink",
    };

    /// <summary>Some selector has a sibling combinator (+, ~) outside :has(): a restyled element restyles its following siblings.</summary>
    public bool HasSiblingCombinators { get; private set; }

    /// <summary>
    /// Some selector has :nth-child(An+B of S) or :nth-last-child(An+B of S): a child restyled for any reason (its custom
    /// element state, a state, a class) can change the index of its siblings in both directions.
    /// </summary>
    public bool HasNthOf { get; private set; }

    /// <summary>
    /// What the recorded class, id and attribute changes of <paramref name="element"/> restyle by the selectors of this set
    /// (#1615): a class, id or attribute no selector uses restyles nothing beyond the element (the style attribute, the
    /// presentational hints and attr() of any other attribute); the attributes the descendants look at restyle its subtree.
    /// </summary>
    public Invalidation InvalidationFor(Element element)
    {
        var result = Invalidation.None;
        if (element.ChangedClasses is { } classes)
        {
            for (var i = 0; i < classes.Count; i++)
            {
                result |= _classInvalidation.GetValueOrDefault(classes[i]);
            }
        }

        if (element.ChangedIds is { } ids)
        {
            for (var i = 0; i < ids.Count; i++)
            {
                result |= _idInvalidation.GetValueOrDefault(ids[i]);
            }
        }

        if (element.ChangedAttributes is { } names)
        {
            for (var i = 0; i < names.Count; i++)
            {
                var name = names[i];
                result |= _attributeInvalidation.GetValueOrDefault(name);
                if (name == "style")
                {
                    result |= Invalidation.Self;
                }
                else if (name is not ("class" or "id"))
                {
                    result |= Invalidation.Self | _anyAttributeInvalidation;
                    if (DescendantAttributes.Contains(name))
                    {
                        result |= Invalidation.Subtree;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Some :has() argument looks at following siblings: a change re-checks the siblings of the changed element too.</summary>
    public bool HasLooksAtSiblings { get; private set; }

    /// <summary>
    /// True if <paramref name="element"/> sits in a bucket of this set's rules (#1616): its id, one of its classes or its tag
    /// is the key of some rule, or the set has a universal rule. Only such an element can match a rule of the set.
    /// </summary>
    public bool InBuckets(Element element)
    {
        if (_universal.Count > 0)
        {
            return true;
        }

        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        if (element.Id is { } id && LookupId(id, quirks) is { Count: > 0 })
        {
            return true;
        }

        var classes = element.ClassList;
        for (var i = 0; i < classes.Count; i++)
        {
            if (LookupClass(classes[i], quirks) is { Count: > 0 })
            {
                return true;
            }
        }

        return _byTag.ContainsKey(element.LocalName);
    }

    /// <summary>True if some rule of the set has a universal rightmost compound (no id, class or tag to bucket it by).</summary>
    public bool HasUniversalRules => _universal.Count > 0;

    /// <summary>True if some rule of the set is for a shadow host (:host), slotted elements (::slotted()) or parts (::part()).</summary>
    public bool HasShadowRules => _hostRules.Count > 0 || _slottedRules.Count > 0 || _partRules.Count > 0;

    /// <summary>True if some rule of the set has ::part().</summary>
    public bool HasPartRules => _partRules.Count > 0;

    /// <summary>The state flags the pseudo-classes after ::part() test on a part element of a shadow tree below.</summary>
    public ElementState PartStates { get; private set; }

    /// <summary>
    /// The ::part() rules of the set that match <paramref name="part"/>, an element in the shadow tree of
    /// <paramref name="host"/>, added with <paramref name="context"/> as cascade context. <paramref name="names"/> are the
    /// part's names as this tree sees them, by the pseudo-element they stand for (None for the element itself, Before for a
    /// ::before exposed through exportparts, ...); <paramref name="scopeHost"/> is the host of this set's tree.
    /// </summary>
    public void MatchPart(Element part, Element host, Element? scopeHost, IReadOnlyList<(PseudoElement Target, HashSet<string> Names)> names,
        int context, List<MatchedRule> result)
    {
        foreach (var rule in _partRules)
        {
            foreach (var (target, set) in names)
            {
                if (target != PseudoElement.None && rule.Selector.PseudoElement != PseudoElement.None
                    || !rule.Selector.Part!.Names.All(set.Contains)
                    || !SelectorMatcher.MatchesPart(rule.Selector, part, host, scopeHost))
                {
                    continue;
                }

                result.Add(target == PseudoElement.None
                    ? rule with { Context = context }
                    : rule with { Context = context, Selector = rule.Selector with { PseudoElement = target } });
            }
        }
    }

    /// <summary>The :host rules of a shadow tree's sets that match its host, added to <paramref name="result"/> as inner context.</summary>
    public void MatchHost(Element host, List<MatchedRule> result)
    {
        foreach (var rule in _hostRules)
        {
            if (SelectorMatcher.Matches(rule.Selector, host, host))
            {
                result.Add(rule with { Context = 1 });
            }
        }
    }

    /// <summary>The ::slotted() rules of a shadow tree's set that match an element slotted into <paramref name="slot"/>.</summary>
    public void MatchSlotted(Element element, SlotElement slot, Element host, List<MatchedRule> result)
    {
        foreach (var rule in _slottedRules)
        {
            if (SelectorMatcher.MatchesSlotted(rule.Selector, element, slot, host))
            {
                result.Add(rule with { Context = 1 });
            }
        }
    }

    /// <summary>
    /// Adds the rules matching <paramref name="element"/> to <paramref name="result"/>, each rule once;
    /// <paramref name="ancestors"/>, the filter of its ancestors, drops those that need an ancestor key none of them has.
    /// </summary>
    public void Match(Element element, List<MatchedRule> result, Element? scopeHost = null, AncestorFilter? ancestors = null)
    {
        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        if (element.Id is { } id)
        {
            AddMatches(LookupId(id, quirks), element, result, this, scopeHost, ancestors);
        }

        var classes = element.ClassList;
        for (var i = 0; i < classes.Count; i++)
        {
            // Every rule sits in one bucket: only a class the element names twice would find its rules twice.
            if (!NamedBefore(classes, i, quirks))
            {
                AddMatches(LookupClass(classes[i], quirks), element, result, this, scopeHost, ancestors);
            }
        }

        AddMatches(_byTag.GetValueOrDefault(element.LocalName), element, result, this, scopeHost, ancestors);
        AddMatches(_universal, element, result, this, scopeHost, ancestors);
    }

    private static bool NamedBefore(ClassList classes, int index, bool quirks)
    {
        var comparison = quirks ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var i = 0; i < index; i++)
        {
            if (string.Equals(classes[i], classes[index], comparison))
            {
                return true;
            }
        }

        return false;
    }

    // Quirks mode matches ids and classes case-insensitively (Selectors 4, 6.6 and 6.7), so the lookup must too: through
    // buckets by the key in any case, built once per rule set on the first lookup in a quirks document (#1617).
    private Dictionary<string, List<MatchedRule>>? _byIdQuirks;
    private Dictionary<string, List<MatchedRule>>? _byClassQuirks;

    private List<MatchedRule>? LookupId(string id, bool quirks) =>
        quirks ? (_byIdQuirks ??= CaseInsensitive(_byId)).GetValueOrDefault(id) : _byId.GetValueOrDefault(id);

    private List<MatchedRule>? LookupClass(string name, bool quirks) =>
        quirks ? (_byClassQuirks ??= CaseInsensitive(_byClass)).GetValueOrDefault(name) : _byClass.GetValueOrDefault(name);

    // The buckets merged by the key in any case, in the order of the case-sensitive buckets.
    private static Dictionary<string, List<MatchedRule>> CaseInsensitive(Dictionary<string, List<MatchedRule>> map)
    {
        var result = new Dictionary<string, List<MatchedRule>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rules) in map)
        {
            if (result.TryGetValue(key, out var merged))
            {
                merged.AddRange(rules);
            }
            else
            {
                result[key] = [.. rules];
            }
        }

        return result;
    }

    private static void AddMatches(List<MatchedRule>? candidates, Element element, List<MatchedRule> result, RuleSet set, Element? scopeHost,
        AncestorFilter? ancestors)
    {
        if (candidates is null)
        {
            return;
        }

        foreach (var candidate in candidates)
        {
            if (SelectorMatcher.Matches(candidate.Selector, element, scopeHost, ancestors, candidate.AncestorHashes)
                && (!set.HasContainerRules || candidate.Containers is not { } containers
                    || ContainerEvaluator.Matches(containers, element, set.ContainerSizes, set._environment)))
            {
                result.Add(candidate);
            }
        }
    }

    private void Add(RuleSource source, IReadOnlyList<CssRule> rules, CssOrigin origin, StyleEnvironment environment, CascadeLayer layer, ref int order)
    {
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case StyleRule style:
                    foreach (var selector in style.Selectors.Selectors)
                    {
                        Index(new MatchedRule(selector, style.Declarations, origin, order, layer) { Rule = style, Source = source });
                    }

                    order++;
                    break;
                case MediaRule media when MediaEvaluator.Matches(media.Media, environment):
                    Add(source, media.Rules, origin, environment, layer, ref order);
                    break;
                case KeyframesRule keyframes:
                    Keyframes[keyframes.Name] = keyframes;
                    break;
                case SupportsRule { Supported: true } supports:
                    Add(source, supports.Rules, origin, environment, layer, ref order);
                    break;
                case LayerBlockRule block:
                    Add(source, block.Rules, origin, environment, block.Name is null ? layer.AddAnonymous() : layer.Find(block.Name), ref order);
                    break;
                case ContainerRule container:
                    HasContainerRules = true;
                    Add(source with { Containers = source.Containers is { } outer ? [.. outer, container] : [container] }, container.Rules, origin, environment, layer, ref order);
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
        rule = rule with { AncestorHashes = AncestorFilter.HashesOf(rule.Selector) };
        NoteStates(rule.Selector);
        NoteHas(rule.Selector, nested: false);
        NoteInvalidation(rule.Selector, null);
        var rightmost = rule.Selector.Compounds[^1].Simple;
        if (rule.Selector.Part is { } part)
        {
            PartStates |= StatesIn(new CompoundSelector(part.PseudoClasses)).InCompound;
            _partRules.Add(rule);
            return;
        }

        if (rule.Selector.Slotted is not null)
        {
            _slottedRules.Add(rule);
            return;
        }

        foreach (var simple in rightmost)
        {
            if (simple is PseudoClassSelector { Kind: PseudoClass.Host or PseudoClass.HostContext })
            {
                _hostRules.Add(rule);
                return;
            }
        }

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

    // The invalidation sets (#1615), as NoteStates for the states: a class, id or attribute in the subject compound restyles
    // the element, left of a child or descendant combinator its subtree, left of a sibling combinator its following siblings;
    // the subject of a selector argument counts as the compound it sits in, its other compounds for every position. The
    // argument of :nth-child(An+B of S) counts for all children of the parent; :has() arguments are the :has() check's work.
    private void NoteInvalidation(ComplexSelector selector, Invalidation? outer)
    {
        var last = selector.Compounds.Count - 1;
        for (var c = 0; c < last; c++)
        {
            if (selector.Combinators[c] is Combinator.NextSibling or Combinator.SubsequentSibling)
            {
                HasSiblingCombinators = true;
                NoteStructural(outer is null ? selector.Compounds[c + 1] : null);
            }
        }

        for (var i = 0; i <= last; i++)
        {
            Invalidation position;
            if (outer is { } around)
            {
                position = i == last ? around : around | Invalidation.Self | Invalidation.Subtree | Invalidation.Siblings;
            }
            else
            {
                position = i == last ? Invalidation.Self : Invalidation.None;
                for (var c = i; c < last; c++)
                {
                    position |= selector.Combinators[c] is Combinator.Child or Combinator.Descendant ? Invalidation.Subtree : Invalidation.Siblings;
                }
            }

            NoteInvalidation(selector.Compounds[i], position, outer is null);
        }
    }

    private void NoteInvalidation(CompoundSelector compound, Invalidation position, bool topLevel)
    {
        var simples = compound.Simple;
        for (var s = 0; s < simples.Count; s++)
        {
            switch (simples[s])
            {
                case IdSelector id:
                    Note(_idInvalidation, id.Id, position);
                    break;
                case ClassSelector @class:
                    Note(_classInvalidation, @class.ClassName, position);
                    break;
                case AttributeSelector attribute:
                    Note(_attributeInvalidation, attribute.LocalName, position);
                    break;
                case PseudoClassSelector pseudo:
                    NoteInvalidation(pseudo, position, topLevel ? compound : null);
                    break;
            }
        }
    }

    private void NoteInvalidation(PseudoClassSelector pseudo, Invalidation position, CompoundSelector? compound)
    {
        switch (pseudo.Kind)
        {
            case PseudoClass.FirstChild or PseudoClass.LastChild or PseudoClass.OnlyChild or PseudoClass.FirstOfType
                or PseudoClass.LastOfType or PseudoClass.OnlyOfType or PseudoClass.NthChild or PseudoClass.NthLastChild
                or PseudoClass.NthOfType or PseudoClass.NthLastOfType:
                NoteStructural(compound);
                HasNthOf |= pseudo.Argument is not null;
                NoteArgument(pseudo, position | Invalidation.AllSiblings);
                break;
            case PseudoClass.Empty:
                NoteChildList(TagOf(compound));
                break;
            case PseudoClass.Not or PseudoClass.Is or PseudoClass.Where:
                NoteArgument(pseudo, position);
                break;
            // :host-context() looks at the host's ancestors: the style engine restyles the subtree of their changes.
            case PseudoClass.HostContext:
                HasHostContext = true;
                break;
            // :has() is re-checked on the ancestors and siblings of a change; a shadow host and its siblings restyle
            // conservatively (:host()); the states are NoteStates' part.
            case PseudoClass.Has or PseudoClass.Host or PseudoClass.Root or PseudoClass.Hover
                or PseudoClass.Active or PseudoClass.Focus or PseudoClass.FocusVisible or PseudoClass.FocusWithin
                or PseudoClass.Target or PseudoClass.Modal or PseudoClass.PopoverOpen or PseudoClass.Fullscreen
                or PseudoClass.Autofill or PseudoClass.Defined or PseudoClass.State:
                break;
            default:
                _anyAttributeInvalidation |= position;
                switch (pseudo.Kind)
                {
                    // The matcher derives them from other elements: the first option of a select, the first submit button of
                    // a form, the checked radio of a group.
                    // Beyond the children of one parent: the select's options in other optgroups, the form's submit buttons
                    // and radios in other containers (HasFormStructural).
                    case PseudoClass.Checked or PseudoClass.Default or PseudoClass.Indeterminate:
                        NoteStructural(compound);
                        HasFormStructural = true;
                        break;
                    // dir=auto looks at the text of the element and all its descendants, and its descendants without a dir
                    // take its direction (HasDir).
                    case PseudoClass.Dir:
                        HasDir = true;
                        break;
                    // The validity of a form, a fieldset or a select comes from its children; that of a required radio
                    // button from its group (HasFormStructural), in the form or the document.
                    case PseudoClass.Valid or PseudoClass.Invalid or PseudoClass.UserValid or PseudoClass.UserInvalid:
                        NoteStructural(compound);
                        HasFormStructural = true;
                        if (TagOf(compound) is { } tag)
                        {
                            NoteChildList(tag);
                        }
                        else
                        {
                            NoteChildList("form");
                            NoteChildList("fieldset");
                            NoteChildList("select");
                            NoteChildList("textarea");
                        }

                        break;
                    // A textarea without a form state takes its value from its text children.
                    case PseudoClass.PlaceholderShown:
                        NoteChildList(TagOf(compound) ?? "textarea");
                        break;
                    // The first legend of a disabled fieldset is not disabled, nor what it contains.
                    case PseudoClass.Disabled or PseudoClass.Enabled or PseudoClass.ReadOnly or PseudoClass.ReadWrite:
                        NoteChildList("fieldset");
                        break;
                }

                NoteArgument(pseudo, position);
                break;
        }
    }

    private void NoteArgument(PseudoClassSelector pseudo, Invalidation position)
    {
        if (pseudo.Argument is { } argument)
        {
            for (var a = 0; a < argument.Selectors.Count; a++)
            {
                NoteInvalidation(argument.Selectors[a], position);
            }
        }
    }

    private static void Note(Dictionary<string, Invalidation> map, string key, Invalidation position) =>
        map[key] = map.GetValueOrDefault(key) | position;

    // Collects the compounds with a :has() and where their result matters: in the subject compound for the element itself,
    // left of a child or descendant combinator for its subtree, left of a sibling combinator for its following siblings. A
    // :has() inside another selector's argument counts for every position.
    private void NoteHas(ComplexSelector selector, bool nested)
    {
        // Index loops: the rule set is built for every sheet change, and an enumerator of an IReadOnlyList allocates.
        var last = selector.Compounds.Count - 1;
        for (var i = 0; i <= last; i++)
        {
            var simples = selector.Compounds[i].Simple;
            for (var s = 0; s < simples.Count; s++)
            {
                if (simples[s] is not PseudoClassSelector { Argument: { } argument } pseudo)
                {
                    continue;
                }

                if (pseudo.Kind != PseudoClass.Has)
                {
                    for (var a = 0; a < argument.Selectors.Count; a++)
                    {
                        NoteHas(argument.Selectors[a], nested: true);
                    }

                    continue;
                }

                var positions = nested ? HasPositions.Subject | HasPositions.Subtree | HasPositions.Siblings
                    : i == last ? HasPositions.Subject : HasPositions.None;
                for (var c = i; c < last && !nested; c++)
                {
                    positions |= selector.Combinators[c] is Combinator.Child or Combinator.Descendant ? HasPositions.Subtree : HasPositions.Siblings;
                }

                var compound = selector.Compounds[i];
                var index = HasCompounds.FindIndex(h => ReferenceEquals(h.Compound, compound));
                if (index >= 0)
                {
                    HasCompounds[index] = HasCompounds[index] with { Positions = HasCompounds[index].Positions | positions };
                }
                else
                {
                    HasCompounds.Add(new HasCompound(compound, positions));
                }

                HasLooksAtSiblings |= argument.Selectors.Any(r => r.Leading is Combinator.NextSibling or Combinator.SubsequentSibling
                    || r.Combinators.Any(c => c is Combinator.NextSibling or Combinator.SubsequentSibling));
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
                PseudoClass.Checked or PseudoClass.Indeterminate or PseudoClass.PlaceholderShown or PseudoClass.Valid
                    or PseudoClass.Invalid or PseudoClass.InRange or PseudoClass.OutOfRange or PseudoClass.State => ElementState.FormState,
                PseudoClass.UserValid or PseudoClass.UserInvalid => ElementState.FormState | ElementState.UserInteracted,
                PseudoClass.Target => ElementState.Target,
                PseudoClass.Modal => ElementState.Modal,
                PseudoClass.PopoverOpen => ElementState.PopoverOpen,
                PseudoClass.Fullscreen => ElementState.Fullscreen,
                PseudoClass.Autofill => ElementState.Autofill,
                _ => ElementState.None,
            };

            // A :has() argument looks at other elements than the one with the state; the :has() check handles it.
            if (pseudo.Argument is { } argument && pseudo.Kind != PseudoClass.Has)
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
/// What a change of a class, an id or an attribute restyles (#1615): the element, its subtree, its following siblings (with
/// their subtrees), all children of its parent (with their subtrees).
/// </summary>
[Flags]
internal enum Invalidation : byte { None = 0, Self = 1, Subtree = 2, Siblings = 4, AllSiblings = 8 }

/// <summary>Where the result of a :has() matters: the element itself, its subtree, its following siblings.</summary>
[Flags]
internal enum HasPositions : byte { None = 0, Subject = 1, Subtree = 2, Siblings = 4 }

/// <summary>A compound selector with a :has() and the positions where it sits in the rules' selectors.</summary>
internal sealed record HasCompound(CompoundSelector Compound, HasPositions Positions);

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
/// Media Queries 4: media types all and screen, or print while laying out for print (#1301), not/only, comma lists; width, height, aspect-ratio and resolution with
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
            var type = query.MediaType == "all"
                || query.MediaType == (environment.MediaType == CssMediaType.Print ? "print" : "screen");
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
    internal static float? ToPx(CssLength length, StyleEnvironment environment) => length.Unit switch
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
