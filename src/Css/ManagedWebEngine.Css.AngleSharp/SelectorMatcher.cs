using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Matches the own selector model against the own DOM, right to left (design 4.3.2: selector matching runs on our DOM,
/// AngleSharp's matcher only works on its own elements). The dynamic pseudo-classes :hover, :active, :focus,
/// :focus-visible and :focus-within match <see cref="Element.State"/>, which Core sets from input; :link matches every
/// a/area/link with href, as nothing is ever visited. The form pseudo-classes (#1234) read the attributes and
/// <see cref="Element.FormState"/> through <see cref="FormValidation"/>; :target and :user-valid/:user-invalid read the
/// state flags Core sets; :has() searches the anchor's descendants or following siblings.
/// </summary>
internal static class SelectorMatcher
{
    /// <summary>
    /// Matches <paramref name="selector"/> against <paramref name="element"/>. <paramref name="scopeHost"/> is the shadow
    /// host when the selector comes from that host's shadow tree (CSS Scoping 3.2): then :host matches the host, which is
    /// featureless otherwise, and combinators reach it from the shadow tree's top elements. A ::slotted() selector never
    /// matches here (see <see cref="MatchesSlotted"/>), nor does a ::part() selector (see <see cref="MatchesPart"/>).
    /// </summary>
    public static bool Matches(ComplexSelector selector, Element element, Element? scopeHost = null) =>
        selector.Slotted is null && selector.Part is null && MatchesFrom(selector, selector.Compounds.Count - 1, element, scopeHost);

    /// <summary>
    /// As <see cref="Matches(ComplexSelector, Element, Element?)"/>, but first drops the selector without walking up when
    /// <paramref name="ancestors"/>, the filter of the element's ancestors, lacks one of <paramref name="ancestorHashes"/>,
    /// the keys the selector needs on ancestors (<see cref="AncestorFilter.HashesOf"/>).
    /// </summary>
    public static bool Matches(ComplexSelector selector, Element element, Element? scopeHost, AncestorFilter? ancestors, int[]? ancestorHashes) =>
        (ancestors is null || ancestorHashes is null || ancestors.MayContainAll(ancestorHashes)) && Matches(selector, element, scopeHost);

    /// <summary>
    /// The caches of one style run (#1619): the results of :has() per anchor and argument, whether a subtree holds a match of a
    /// one-compound relative selector, and the default button per form. Valid only while the DOM and the element states stay
    /// as they are, which holds during a style update; <see cref="BeginRun"/> starts them, disposing its result ends them.
    /// </summary>
    [ThreadStatic]
    private static RunCaches? t_run;

    public static RunScope BeginRun()
    {
        if (t_run is not null)
        {
            return default;
        }

        t_run = new RunCaches();
        return new RunScope(true);
    }

    internal readonly struct RunScope(bool owner) : IDisposable
    {
        public void Dispose()
        {
            if (owner)
            {
                t_run = null;
            }
        }
    }

    private sealed class RunCaches
    {
        public readonly Dictionary<(Element, object), bool> Has = new(PairComparer.Instance);
        public readonly Dictionary<(Element, object), bool> Subtree = new(PairComparer.Instance);
        public readonly Dictionary<Element, Element?> DefaultButtons = new(ReferenceEqualityComparer.Instance);
    }

    // By reference: selector records compare by value, which is slow and not what a cache of one selector object needs.
    private sealed class PairComparer : IEqualityComparer<(Element, object)>
    {
        public static readonly PairComparer Instance = new();

        public bool Equals((Element, object) x, (Element, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);

        public int GetHashCode((Element, object) obj) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Item1), RuntimeHelpers.GetHashCode(obj.Item2));
    }

    /// <summary>
    /// A ::part() selector of the tree <paramref name="host"/> is in (<paramref name="scopeHost"/> is that tree's host, or
    /// <paramref name="host"/> itself for <c>:host::part()</c> in its own shadow tree): the host matches the compounds and
    /// <paramref name="part"/>, an element of the host's shadow tree whose part names the caller checked, matches the
    /// pseudo-classes after ::part(). Those that need tree information (structural ones, :has(), :host) never match there
    /// (CSS Shadow Parts 4.1).
    /// </summary>
    public static bool MatchesPart(ComplexSelector selector, Element part, Element host, Element? scopeHost)
    {
        if (selector.Part is not { } partSelector)
        {
            return false;
        }

        foreach (var pseudo in partSelector.PseudoClasses)
        {
            if (!IsLocal(pseudo) || !MatchesPseudoClass(pseudo, part))
            {
                return false;
            }
        }

        return MatchesFrom(selector, selector.Compounds.Count - 1, host, scopeHost);
    }

    // A pseudo-class that looks only at the element itself; :not(), :is() and :where() if their arguments are such
    // compounds.
    private static bool IsLocal(PseudoClassSelector pseudo) => pseudo.Kind switch
    {
        PseudoClass.Root or PseudoClass.Empty or PseudoClass.FirstChild or PseudoClass.LastChild or PseudoClass.OnlyChild
            or PseudoClass.FirstOfType or PseudoClass.LastOfType or PseudoClass.OnlyOfType or PseudoClass.NthChild
            or PseudoClass.NthLastChild or PseudoClass.NthOfType or PseudoClass.NthLastOfType or PseudoClass.Has
            or PseudoClass.Host or PseudoClass.HostContext => false,
        PseudoClass.Not or PseudoClass.Is or PseudoClass.Where => pseudo.Argument is { } argument
            && argument.Selectors.All(s => s.Compounds.Count == 1 && s.Part is null && s.Slotted is null
                && s.PseudoElement == PseudoElement.None
                && s.Compounds[0].Simple.All(simple => simple is PseudoClassSelector inner && IsLocal(inner))),
        _ => true,
    };

    /// <summary>
    /// A ::slotted() selector of the shadow tree of <paramref name="scopeHost"/>: <paramref name="element"/> matches the
    /// argument and its <paramref name="slot"/> matches the compounds.
    /// </summary>
    public static bool MatchesSlotted(ComplexSelector selector, Element element, SlotElement slot, Element scopeHost) =>
        selector.Slotted is { } argument && MatchesAny(argument, element)
        && MatchesFrom(selector, selector.Compounds.Count - 1, slot, scopeHost);

    public static bool MatchesAny(SelectorList list, Element element, Element? scopeHost = null)
    {
        var selectors = list.Selectors;
        for (var i = 0; i < selectors.Count; i++)
        {
            if (Matches(selectors[i], element, scopeHost))
            {
                return true;
            }
        }

        return false;
    }

    // Right to left from compound index; for a relative selector of :has() the leftmost compound must also stand in the
    // leading combinator's relation to the anchor.
    private static bool MatchesFrom(ComplexSelector selector, int index, Element element, Element? scopeHost, Element? anchor = null)
    {
        if (!MatchesCompound(selector.Compounds[index], element, scopeHost))
        {
            return false;
        }

        if (index == 0)
        {
            return anchor is null || Related(anchor, element, selector.Leading ?? Combinator.Descendant);
        }

        if (element == scopeHost)
        {
            // Nothing of the shadow tree is above or beside its host.
            return false;
        }

        switch (selector.Combinators[index - 1])
        {
            case Combinator.Child:
                return ParentOf(element, scopeHost) is { } parent && MatchesFrom(selector, index - 1, parent, scopeHost, anchor);
            case Combinator.Descendant:
                for (var ancestor = ParentOf(element, scopeHost); ancestor is not null; ancestor = ParentOf(ancestor, scopeHost))
                {
                    if (MatchesFrom(selector, index - 1, ancestor, scopeHost, anchor))
                    {
                        return true;
                    }
                }

                return false;
            case Combinator.NextSibling:
                return element.PreviousElementSibling is { } previous && MatchesFrom(selector, index - 1, previous, scopeHost, anchor);
            default:
                for (var sibling = element.PreviousElementSibling; sibling is not null; sibling = sibling.PreviousElementSibling)
                {
                    if (MatchesFrom(selector, index - 1, sibling, scopeHost, anchor))
                    {
                        return true;
                    }
                }

                return false;
        }
    }

    // True if element stands in the combinator's relation to anchor (anchor on the left).
    private static bool Related(Element anchor, Element element, Combinator combinator)
    {
        switch (combinator)
        {
            case Combinator.Child:
                return element.ParentElement == anchor;
            case Combinator.Descendant:
                for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
                {
                    if (ancestor == anchor)
                    {
                        return true;
                    }
                }

                return false;
            case Combinator.NextSibling:
                return element.PreviousElementSibling == anchor;
            default:
                for (var sibling = element.PreviousElementSibling; sibling is not null; sibling = sibling.PreviousElementSibling)
                {
                    if (sibling == anchor)
                    {
                        return true;
                    }
                }

                return false;
        }
    }

    // :has(): some element in the anchor's search scope matches one relative selector (Selectors 4, 4.5). The scope is the
    // anchor's descendants, or for a leading sibling combinator its following siblings (with their descendants when the
    // relative selector goes down further).
    private static bool MatchesHas(SelectorList argument, Element anchor)
    {
        if (t_run is not { } run)
        {
            return MatchesHasUncached(argument, anchor);
        }

        if (!run.Has.TryGetValue((anchor, argument), out var result))
        {
            result = MatchesHasUncached(argument, anchor);
            run.Has[(anchor, argument)] = result;
        }

        return result;
    }

    private static bool MatchesHasUncached(SelectorList argument, Element anchor)
    {
        foreach (var relative in argument.Selectors)
        {
            var leading = relative.Leading ?? Combinator.Descendant;
            if (leading is Combinator.Child or Combinator.Descendant)
            {
                if (leading == Combinator.Descendant && relative.Compounds.Count == 1
                    ? SubtreeMatches(anchor, relative)
                    : AnyDescendant(anchor, relative, anchor, MaxDepth(relative)))
                {
                    return true;
                }

                continue;
            }

            var downwards = relative.Combinators.Any(c => c is Combinator.Child or Combinator.Descendant);
            for (var sibling = anchor.NextElementSibling; sibling is not null; sibling = sibling.NextElementSibling)
            {
                if (MatchesFrom(relative, relative.Compounds.Count - 1, sibling, null, anchor) || (downwards && AnyDescendant(sibling, relative, anchor, MaxDepth(relative))))
                {
                    return true;
                }

                if (leading == Combinator.NextSibling && !downwards && relative.Combinators.Count == 0)
                {
                    break;
                }
            }
        }

        return false;
    }

    private static bool AnyDescendant(Element root, ComplexSelector relative, Element anchor, int depth)
    {
        if (depth <= 0)
        {
            return false;
        }

        for (var child = root.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (MatchesFrom(relative, relative.Compounds.Count - 1, child, null, anchor) || AnyDescendant(child, relative, anchor, depth - 1))
            {
                return true;
            }
        }

        return false;
    }

    // How deep below the search root a subject of the relative selector can sit: without a descendant combinator (leading
    // one included) only one level per child combinator, so the search stops there instead of running through the content.
    private static int MaxDepth(ComplexSelector relative)
    {
        if ((relative.Leading ?? Combinator.Descendant) == Combinator.Descendant)
        {
            return int.MaxValue;
        }

        var depth = relative.Leading == Combinator.Child ? 1 : 0;
        foreach (var combinator in relative.Combinators)
        {
            if (combinator == Combinator.Descendant)
            {
                return int.MaxValue;
            }

            if (combinator == Combinator.Child)
            {
                depth++;
            }
        }

        return depth;
    }

    // :has(compound): some descendant of root matches the one compound. Within a style run the answer of each element's
    // subtree is kept, so the anchors of one subtree share the walk instead of each running through it again.
    private static bool SubtreeMatches(Element root, ComplexSelector relative)
    {
        var run = t_run;
        if (run is not null && run.Subtree.TryGetValue((root, relative), out var cached))
        {
            return cached;
        }

        var result = false;
        for (var child = root.FirstElementChild; child is not null && !result; child = child.NextElementSibling)
        {
            result = MatchesCompound(relative.Compounds[0], child) || SubtreeMatches(child, relative);
        }

        if (run is not null)
        {
            run.Subtree[(root, relative)] = result;
        }

        return result;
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

    internal static bool MatchesCompound(CompoundSelector compound, Element element, Element? scopeHost = null)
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

        // An index loop: foreach over the list interface would allocate an enumerator per compound tested (#1618).
        // The cheap keys first, :has() last: it searches the content, and most elements fail the compound's tag, class or id.
        var simples = compound.Simple;
        var has = false;
        for (var i = 0; i < simples.Count; i++)
        {
            if (simples[i] is PseudoClassSelector { Kind: PseudoClass.Has })
            {
                has = true;
            }
            else if (!MatchesSimple(simples[i], element))
            {
                return false;
            }
        }

        if (has)
        {
            for (var i = 0; i < simples.Count; i++)
            {
                if (simples[i] is PseudoClassSelector { Kind: PseudoClass.Has } && !MatchesSimple(simples[i], element))
                {
                    return false;
                }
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
        // :defined (HTML 4.16.3): a built-in or uncustomized element, or a custom element after its constructor ran.
        PseudoClass.Defined => element.CustomElementState is CustomElementState.Uncustomized or CustomElementState.Custom,
        PseudoClass.Active => (element.State & ElementState.Active) != 0,
        PseudoClass.Focus => (element.State & ElementState.Focus) != 0,
        PseudoClass.FocusVisible => (element.State & ElementState.FocusVisible) != 0,
        PseudoClass.FocusWithin => (element.State & ElementState.FocusWithin) != 0,
        PseudoClass.Checked => IsChecked(element),
        PseudoClass.Indeterminate => IsIndeterminate(element),
        PseudoClass.Default => IsDefault(element),
        PseudoClass.Disabled => CanBeDisabled(element) && FormValidation.IsDisabled(element),
        PseudoClass.Enabled => CanBeDisabled(element) && !FormValidation.IsDisabled(element),
        PseudoClass.Required => SupportsRequired(element) && element.HasAttribute("required"),
        PseudoClass.Optional => SupportsRequired(element) && !element.HasAttribute("required"),
        PseudoClass.ReadWrite => IsReadWrite(element),
        PseudoClass.ReadOnly => element.IsHtml && !IsReadWrite(element),
        PseudoClass.PlaceholderShown => IsPlaceholderShown(element),
        PseudoClass.Valid => IsValidationCandidate(element) && FormValidation.ValidationMessage(element) is null,
        PseudoClass.Invalid => IsValidationCandidate(element) && FormValidation.ValidationMessage(element) is not null,
        PseudoClass.UserValid => (element.State & ElementState.UserInteracted) != 0 && IsValidationCandidate(element) && FormValidation.ValidationMessage(element) is null,
        PseudoClass.UserInvalid => (element.State & ElementState.UserInteracted) != 0 && IsValidationCandidate(element) && FormValidation.ValidationMessage(element) is not null,
        PseudoClass.InRange => InRange(element) == true,
        PseudoClass.OutOfRange => InRange(element) == false,
        PseudoClass.Target => (element.State & ElementState.Target) != 0,
        PseudoClass.Autofill => (element.State & ElementState.Autofill) != 0,
        PseudoClass.Lang => pseudo.Values is { } ranges && MatchesLang(element, ranges),
        PseudoClass.Dir => pseudo.Values is [var direction] && direction == (IsRtl(element) ? "rtl" : "ltr"),
        PseudoClass.Has => pseudo.Argument is { } relative && MatchesHas(relative, element),
        PseudoClass.State => pseudo.Values is [var state] && element.Internals?.HasState(state) == true,
        PseudoClass.Modal => (element.State & ElementState.Modal) != 0,
        PseudoClass.PopoverOpen => (element.State & ElementState.PopoverOpen) != 0,
        PseudoClass.Fullscreen => (element.State & ElementState.Fullscreen) != 0,
        _ => false,
    };

    private static bool IsHtmlElement(Element element, string name) => element.IsHtml && element.LocalName == name;

    private static bool IsInputOfType(Element element, params string[] types) =>
        IsHtmlElement(element, "input") && types.Contains(FormValidation.InputType(element));

    // :checked: a checked checkbox or radio button, a selected option (HTML 4.16.3).
    private static bool IsChecked(Element element) =>
        (FormValidation.IsCheckbox(element) || FormValidation.IsRadio(element)) ? FormControlState.IsChecked(element)
        : IsHtmlElement(element, "option") && IsSelected(element);

    // An option's selectedness; a drop-down without a selected option shows its first enabled one as selected.
    private static bool IsSelected(Element option)
    {
        if (FormControlState.IsSelected(option))
        {
            return true;
        }

        var select = option.ParentElement is { LocalName: "optgroup" } group ? group.ParentElement : option.ParentElement;
        if (select is null || !FormValidation.IsSelect(select) || !FormValidation.IsDropDown(select))
        {
            return false;
        }

        var options = FormValidation.Options(select);
        return !options.Any(FormControlState.IsSelected) && options.FirstOrDefault(o => !FormValidation.IsDisabled(o)) == option;
    }

    // :indeterminate: a radio button whose whole group is unchecked, a progress element without a value (HTML 4.16.3).
    // (The checkbox's indeterminate IDL attribute is a script API, which is not part of #1234.)
    private static bool IsIndeterminate(Element element) =>
        FormValidation.IsRadio(element) ? !FormValidation.RadioGroup(element).Any(FormControlState.IsChecked)
        : IsHtmlElement(element, "progress") && !element.HasAttribute("value");

    // :default: a checkbox or radio button with the checked attribute, an option with the selected attribute, and the form's
    // default button (its first submit button).
    private static bool IsDefault(Element element)
    {
        if (FormValidation.IsCheckbox(element) || FormValidation.IsRadio(element))
        {
            return element.HasAttribute("checked");
        }

        if (IsHtmlElement(element, "option"))
        {
            return element.HasAttribute("selected");
        }

        if (!IsSubmitButton(element) || FormValidation.FormOwner(element) is not { } form)
        {
            return false;
        }

        return DefaultButton(form) == element;
    }

    // The form's default button: its first submit button in tree order. A control outside the form belongs to it only through
    // its form attribute naming the form's id, so only the form's own descendants are searched, unless the form has an id and
    // some element of the document has a form attribute: then the document is, once per form and style run.
    private static Element? DefaultButton(Element form)
    {
        var run = t_run;
        if (run is not null && run.DefaultButtons.TryGetValue(form, out var cached))
        {
            return cached;
        }

        Node root = form.NodeDocument.HasFormAttributes && form.GetAttribute("id") is { Length: > 0 } ? form.NodeDocument : form;
        var button = FormValidation.Descendants(root).FirstOrDefault(e => IsSubmitButton(e) && FormValidation.FormOwner(e) == form);
        if (run is not null)
        {
            run.DefaultButtons[form] = button;
        }

        return button;
    }

    private static bool IsSubmitButton(Element element) => element.IsHtml && (element.LocalName == "button"
        ? element.GetAttribute("type")?.Trim().ToLowerInvariant() is not ("reset" or "button")
        : IsInputOfType(element, "submit", "image"));

    // The elements that can be disabled: button, input, select, textarea, optgroup, option, fieldset (HTML 4.16.3).
    private static bool CanBeDisabled(Element element) =>
        element.IsHtml && element.LocalName is "button" or "input" or "select" or "textarea" or "optgroup" or "option" or "fieldset"
        || FormValidation.IsFormAssociatedCustomElement(element);

    // :required/:optional apply to input (types with required), select and textarea.
    private static bool SupportsRequired(Element element) => element.IsHtml && (element.LocalName is "select" or "textarea"
        || element.LocalName == "input" && FormValidation.InputType(element) is not ("hidden" or "range" or "color" or "submit" or "reset" or "button" or "image"));

    // :read-write: a mutable text control (no readonly, not disabled), or an editable element (HTML 4.16.3).
    private static bool IsReadWrite(Element element)
    {
        if (FormValidation.IsTextControl(element) || IsInputOfType(element, "date", "time", "datetime-local", "month", "week"))
        {
            return !element.HasAttribute("readonly") && !FormValidation.IsDisabled(element);
        }

        // An editing host or editable element (#1385): the same rules as isContentEditable.
        return ContentEditable.IsContentEditable(element);
    }

    // :placeholder-shown: a text control with a placeholder attribute that shows it because its value is empty.
    private static bool IsPlaceholderShown(Element element) =>
        FormValidation.IsTextControl(element) && element.HasAttribute("placeholder") && FormValidation.ValueOf(element).Length == 0;

    // Candidates for constraint validation: listed, submittable elements that are not barred (HTML 4.10.20.1).
    private static bool IsValidationCandidate(Element element) => (element.IsHtml
        && (element.LocalName is "select" or "textarea"
            || element.LocalName == "input" && FormValidation.InputType(element) is not ("hidden" or "reset" or "button" or "submit" or "image"))
            || FormValidation.IsFormAssociatedCustomElement(element))
        && !FormValidation.IsDisabled(element) && !(element.HasAttribute("readonly") && element.LocalName != "select");

    // :in-range/:out-of-range: an input of type number or range with a min or max; null when neither applies.
    private static bool? InRange(Element element)
    {
        if (!IsInputOfType(element, "number", "range"))
        {
            return null;
        }

        var hasMin = FormValidation.TryNumber(element.GetAttribute("min"), out var min);
        var hasMax = FormValidation.TryNumber(element.GetAttribute("max"), out var max);
        if (!hasMin && !hasMax && FormValidation.InputType(element) == "number")
        {
            return null;
        }

        if (!FormValidation.TryNumber(FormValidation.ValueOf(element), out var value))
        {
            return true;
        }

        return !(hasMin && value < min) && !(hasMax && value > max);
    }

    // :lang(): the element's language (its or the nearest ancestor's lang or xml:lang attribute, else the document's
    // Content-Language) matches one of the ranges by extended filtering (RFC 4647, 3.3.2), "*" for any.
    private static bool MatchesLang(Element element, IReadOnlyList<string> ranges)
    {
        string? language = null;
        for (var current = element; current is not null && language is null; current = current.ParentElement)
        {
            language = current.GetAttributeNS(Dom.Namespaces.Xml, "lang") ?? current.GetAttribute("lang");
        }

        language ??= element.NodeDocument.ContentLanguage;
        if (language is null)
        {
            return false;
        }

        foreach (var range in ranges)
        {
            if (MatchesRange(language, range))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesRange(string language, string range)
    {
        var tags = language.Split('-');
        var subtags = range.Split('-');
        if (language.Length == 0)
        {
            return range.Length == 0;
        }

        if (!(subtags[0] == "*" || string.Equals(subtags[0], tags[0], StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var t = 1;
        for (var r = 1; r < subtags.Length; r++)
        {
            if (subtags[r] == "*")
            {
                continue;
            }

            while (t < tags.Length && !string.Equals(tags[t], subtags[r], StringComparison.OrdinalIgnoreCase))
            {
                if (tags[t].Length == 1)
                {
                    return false;
                }

                t++;
            }

            if (t >= tags.Length)
            {
                return false;
            }

            t++;
        }

        return true;
    }

    // The directionality (HTML 3.2.6.4): dir=ltr/rtl, dir=auto (and bdi without dir) from the first strong character of the
    // text (the value of a text control), else the parent's; the root is ltr.
    private static bool IsRtl(Element element)
    {
        for (var current = element; current is not null; current = current.ParentElement)
        {
            var dir = current.IsHtml ? current.GetAttribute("dir")?.Trim().ToLowerInvariant() : null;
            if (dir == "rtl")
            {
                return true;
            }

            if (dir == "ltr")
            {
                return false;
            }

            if (dir == "auto" || dir is null && IsHtmlElement(current, "bdi"))
            {
                var text = FormValidation.IsTextControl(current) ? FormValidation.ValueOf(current) : current.TextContent ?? string.Empty;
                foreach (var c in text)
                {
                    if (IsStrongRtl(c))
                    {
                        return true;
                    }

                    if (char.IsLetter(c))
                    {
                        return false;
                    }
                }

                return false;
            }
        }

        return false;
    }

    // Hebrew, Arabic, Syriac, Thaana, NKo and the Hebrew and Arabic presentation forms.
    private static bool IsStrongRtl(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF';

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

    // The 1-based position of the element among its siblings in one direction, counting only the filtered ones: from the
    // parent's index cache without a selector, by counting with one (its result depends on states, not only on the children).
    private static int CountSiblings(Element element, bool backwards, bool sameType, SelectorList? of)
    {
        if (of is null)
        {
            return ChildIndexes.Of(element, backwards, sameType);
        }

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

            if (!MatchesAny(of, sibling))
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
