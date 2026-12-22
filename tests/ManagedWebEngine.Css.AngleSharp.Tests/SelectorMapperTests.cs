using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class SelectorMapperTests
{
    [Fact]
    public void Any_namespace_prefix_maps_to_a_type_selector_without_namespace()
    {
        var selector = Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse("*|p.x")).Selectors);

        Assert.Equal([new TypeSelector(null, "p"), new ClassSelector("x")], Assert.Single(selector.Compounds).Simple);
        Assert.Empty(selector.Combinators);
    }

    [Fact]
    public void Named_namespace_prefix_without_namespace_rules_drops_the_selector()
    {
        Assert.Null(SelectorMapper.Parse("svg|rect"));
    }

    [Fact]
    public void One_invalid_selector_invalidates_the_whole_list()
    {
        Assert.Null(SelectorMapper.Parse("p, div:unknown-thing"));
    }

    [Fact]
    public void Modal_popover_open_and_backdrop_map_to_their_kinds()
    {
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse("dialog:modal, [popover]:popover-open, dialog::backdrop"));

        Assert.Equal(PseudoClass.Modal, ((PseudoClassSelector)list.Selectors[0].Compounds[0].Simple[1]).Kind);
        Assert.Equal(PseudoClass.PopoverOpen, ((PseudoClassSelector)list.Selectors[1].Compounds[0].Simple[1]).Kind);
        Assert.Equal(PseudoElement.Backdrop, list.Selectors[2].PseudoElement);
    }

    [Fact]
    public void Single_colon_before_and_after_are_the_pseudo_elements()
    {
        // CSS 2.1 syntax, kept by Selectors 4 (3.6.1) for the four legacy pseudo-elements: Acid2's nose (#1483).
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse(".b:before, .b:AFTER, .a::before"));

        Assert.Equal(PseudoElement.Before, list.Selectors[0].PseudoElement);
        Assert.Equal(PseudoElement.After, list.Selectors[1].PseudoElement);
        Assert.Equal(PseudoElement.Before, list.Selectors[2].PseudoElement);
        Assert.Equal([new ClassSelector("b")], Assert.Single(list.Selectors[0].Compounds).Simple);
    }

    [Fact]
    public void Is_and_where_carry_their_argument()
    {
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse(":is(h1, h2), :where(.a)"));

        var @is = (PseudoClassSelector)list.Selectors[0].Compounds[0].Simple[0];
        var where = (PseudoClassSelector)list.Selectors[1].Compounds[0].Simple[0];
        Assert.Equal(PseudoClass.Is, @is.Kind);
        Assert.Equal(2, @is.Argument!.Selectors.Count);
        Assert.Equal(PseudoClass.Where, where.Kind);
        Assert.Equal(default, list.Selectors[1].Specificity);
    }

    [Fact]
    public void Nth_of_type_and_nth_last_child()
    {
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse("p:nth-of-type(2n), p:nth-last-child(-n+3)"));

        var ofType = (PseudoClassSelector)list.Selectors[0].Compounds[0].Simple[1];
        var lastChild = (PseudoClassSelector)list.Selectors[1].Compounds[0].Simple[1];
        Assert.Equal(PseudoClass.NthOfType, ofType.Kind);
        Assert.Equal(new NthPattern(2, 0), ofType.Nth);
        Assert.Null(ofType.Argument);
        Assert.Equal(PseudoClass.NthLastChild, lastChild.Kind);
        Assert.Equal(new NthPattern(-1, 3), lastChild.Nth);
    }

    [Fact]
    public void Pseudo_element_sits_on_the_last_compound_and_adds_type_specificity()
    {
        var selector = Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse("ul li::after")).Selectors);

        Assert.Equal(PseudoElement.After, selector.PseudoElement);
        Assert.Equal(new Specificity(0, 0, 3), selector.Specificity);
    }

    [Fact]
    public void Dynamic_pseudo_classes_parse()
    {
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse("a:hover, a:active, a:focus, a:any-link"));

        Assert.Equal(
            [PseudoClass.Hover, PseudoClass.Active, PseudoClass.Focus, PseudoClass.AnyLink],
            list.Selectors.Select(s => ((PseudoClassSelector)s.Compounds[0].Simple[1]).Kind));
    }

    [Fact]
    public void Focus_visible_and_focus_within_parse()
    {
        var list = Assert.IsType<SelectorList>(SelectorMapper.Parse("a:focus-visible, nav:focus-within"));

        Assert.Equal(
            [PseudoClass.FocusVisible, PseudoClass.FocusWithin],
            list.Selectors.Select(s => ((PseudoClassSelector)s.Compounds[0].Simple[1]).Kind));
    }
}
