using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Tests;

public sealed class InputStateTests
{
    private readonly Document _document = new(Fakes.Url("https://example.test/"));
    private readonly Element _html;
    private readonly Element _body;

    public InputStateTests()
    {
        _html = Add(_document, "html");
        _body = Add(_html, "body");
    }

    [Fact]
    public void Hover_applies_to_the_target_and_its_ancestors()
    {
        var nav = Add(_body, "nav");
        var a = Add(nav, "a", ("href", "/x"));
        var text = a.AppendChild(_document.CreateTextNode("link"));
        var input = new InputState();

        input.Hover(text);

        Assert.All([_html, _body, nav, a], e => Assert.True(e.State.HasFlag(ElementState.Hover)));
    }

    [Fact]
    public void Moving_to_a_sibling_keeps_the_common_ancestors_and_leaving_clears_the_chain()
    {
        var ul = Add(_body, "ul");
        var first = Add(ul, "li");
        var second = Add(ul, "li");
        var input = new InputState();
        input.Hover(first);
        ClearFlags(_document);

        input.Hover(second);

        Assert.False(first.State.HasFlag(ElementState.Hover));
        Assert.True(second.State.HasFlag(ElementState.Hover));
        Assert.True(ul.State.HasFlag(ElementState.Hover));
        Assert.False(ul.Flags.HasFlag(NodeFlags.StateStyleDirty));
        Assert.True(first.Flags.HasFlag(NodeFlags.StateStyleDirty));

        input.Hover(null);

        Assert.All([_html, _body, ul, first, second], e => Assert.Equal(ElementState.None, e.State));
    }

    [Fact]
    public void Active_holds_while_pressed()
    {
        var div = Add(_body, "div");
        var span = Add(div, "span");
        var input = new InputState();

        input.Press(span);
        Assert.All([_html, _body, div, span], e => Assert.True(e.State.HasFlag(ElementState.Active)));

        input.Release();
        Assert.All([_html, _body, div, span], e => Assert.False(e.State.HasFlag(ElementState.Active)));
    }

    [Fact]
    public void Clicking_focuses_the_nearest_focusable_ancestor_without_focus_visible()
    {
        var p = Add(_body, "p");
        var a = Add(p, "a", ("href", "/x"));
        var span = Add(a, "span");
        var input = new InputState();

        input.Press(span);

        Assert.Same(a, input.Focused);
        Assert.Equal(ElementState.Focus | ElementState.FocusWithin | ElementState.Active, a.State);
        Assert.False(span.State.HasFlag(ElementState.Focus));
        Assert.All([_html, _body, p], e => Assert.Equal(ElementState.FocusWithin | ElementState.Active, e.State));
    }

    [Fact]
    public void Clicking_outside_focusable_elements_removes_the_focus()
    {
        var a = Add(_body, "a", ("href", "/x"));
        var p = Add(_body, "p");
        var input = new InputState();
        input.Press(a);
        input.Release();

        input.Press(p);

        Assert.Null(input.Focused);
        Assert.Equal(ElementState.None, a.State & (ElementState.Focus | ElementState.FocusWithin));
        Assert.False(_body.State.HasFlag(ElementState.FocusWithin));
    }

    [Fact]
    public void Tab_moves_the_focus_in_tree_order_with_focus_visible_and_wraps()
    {
        var first = Add(_body, "a", ("href", "/1"));
        Add(_body, "a"); // no href: not focusable
        var div = Add(_body, "div");
        var button = Add(div, "button");
        Add(_body, "input", ("type", "hidden"));
        Add(_body, "span", ("tabindex", "-1")); // focusable, but not by Tab
        var custom = Add(_body, "span", ("tabindex", "0"));
        var input = new InputState();

        input.MoveFocus(_document, backwards: false);
        Assert.Same(first, input.Focused);
        Assert.Equal(ElementState.Focus | ElementState.FocusVisible | ElementState.FocusWithin, first.State);

        input.MoveFocus(_document, backwards: false);
        Assert.Same(button, input.Focused);
        Assert.Equal(ElementState.None, first.State);
        Assert.True(div.State.HasFlag(ElementState.FocusWithin));

        input.MoveFocus(_document, backwards: false);
        Assert.Same(custom, input.Focused);
        Assert.False(div.State.HasFlag(ElementState.FocusWithin));

        input.MoveFocus(_document, backwards: false);
        Assert.Same(first, input.Focused);

        input.MoveFocus(_document, backwards: true);
        Assert.Same(custom, input.Focused);
        input.MoveFocus(_document, backwards: true);
        Assert.Same(button, input.Focused);
    }

    [Fact]
    public void Tab_visits_positive_tabindex_first_in_ascending_order_then_the_rest_in_tree_order()
    {
        var plain = Add(_body, "input");
        var three = Add(_body, "button", ("tabindex", "3"));
        var one = Add(_body, "a", ("href", "/1"), ("tabindex", "1"));
        var zero = Add(_body, "span", ("tabindex", "0"));
        var threeAgain = Add(_body, "textarea", ("tabindex", "3"));
        var input = new InputState();

        var visited = new List<Element>();
        for (var i = 0; i < 5; i++)
        {
            input.MoveFocus(_document, backwards: false);
            visited.Add(input.Focused!);
        }

        Assert.Equal([one, three, threeAgain, plain, zero], visited);
    }

    [Fact]
    public void Tab_skips_the_hidden_content_of_a_closed_details_element_but_visits_its_summary()
    {
        var closed = Add(_body, "details");
        var summary = Add(closed, "summary");
        Add(closed, "a", ("href", "/hidden"));
        var open = Add(_body, "details", ("open", ""));
        Add(open, "summary");
        var shown = Add(open, "button");
        var input = new InputState();

        var visited = new List<Element>();
        for (var i = 0; i < 3; i++)
        {
            input.MoveFocus(_document, backwards: false);
            visited.Add(input.Focused!);
        }

        Assert.Equal([summary, open.FirstElementChild!, shown], visited);
    }

    [Fact]
    public void Pointer_focus_on_a_text_field_is_focus_visible()
    {
        var field = Add(_body, "input");
        var input = new InputState();

        input.Press(field);

        Assert.True(field.State.HasFlag(ElementState.FocusVisible));
    }

    [Fact]
    public void Focus_visible_only_after_keyboard_focus()
    {
        var first = Add(_body, "a", ("href", "/1"));
        var second = Add(_body, "a", ("href", "/2"));
        var input = new InputState();

        input.Press(first);
        Assert.False(first.State.HasFlag(ElementState.FocusVisible));

        input.MoveFocus(_document, backwards: false);
        Assert.Same(second, input.Focused);
        Assert.True(second.State.HasFlag(ElementState.FocusVisible));

        input.Press(second);
        Assert.Equal(ElementState.Focus, second.State & (ElementState.Focus | ElementState.FocusVisible));
    }

    [Theory]
    [InlineData("<a href>", true)]
    [InlineData("<a>", false)]
    [InlineData("<area href>", true)]
    [InlineData("<input>", true)]
    [InlineData("<input disabled>", false)]
    [InlineData("<select>", true)]
    [InlineData("<textarea>", true)]
    [InlineData("<div tabindex>", true)]
    [InlineData("<div>", false)]
    public void Focusable_elements(string markup, bool focusable)
    {
        var parts = markup.Trim('<', '>').Split(' ');
        var element = Add(_body, parts[0], [.. parts.Skip(1).Select(name => (name, name == "tabindex" ? "0" : ""))]);

        Assert.Equal(focusable, InputState.IsFocusable(element));
    }

    private Element Add(Node parent, string name, params (string Name, string Value)[] attributes)
    {
        var element = _document.CreateElement(name);
        foreach (var (attributeName, value) in attributes)
        {
            element.SetAttribute(attributeName, value);
        }

        parent.AppendChild(element);
        return element;
    }

    private static void ClearFlags(Node node)
    {
        node.ClearStyleFlags();
        foreach (var child in node.ChildNodes)
        {
            ClearFlags(child);
        }
    }
}
