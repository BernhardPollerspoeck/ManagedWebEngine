using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The cursor Core sends for the node under the pointer.</summary>
public sealed class CursorTests
{
    private static readonly Url Base = Fakes.Url("https://example.test/");

    private readonly Document _document = new(Base);
    private readonly Element _body;

    public CursorTests()
    {
        _body = Styled(_document, "body", Cursor.Auto);
        _document.AppendChild(_body);
    }

    [Fact]
    public void Text_in_a_paragraph_shows_the_text_cursor()
    {
        var p = Add(_body, "p", Cursor.Auto);
        var text = AddText(p, "words");

        Assert.Equal(CursorKind.Text, Page.CursorOf(text));
        Assert.Equal(CursorKind.Default, Page.CursorOf(p));
    }

    [Fact]
    public void A_link_shows_the_pointer()
    {
        var a = Add(_body, "a", Cursor.Auto);
        a.SetAttribute("href", "next.html");
        var text = AddText(Add(a, "span", Cursor.Auto), "next");

        Assert.Equal(CursorKind.Pointer, Page.CursorOf(text));
        Assert.Equal(CursorKind.Pointer, Page.CursorOf(a));
    }

    [Fact]
    public void An_element_with_cursor_move_shows_the_declared_cursor()
    {
        var div = Add(_body, "div", Cursor.Move);
        var text = AddText(div, "drag me");

        Assert.Equal(CursorKind.Move, Page.CursorOf(div));
        Assert.Equal(CursorKind.Move, Page.CursorOf(text));
    }

    [Fact]
    public void A_declared_cursor_wins_over_the_link_pointer()
    {
        var a = Add(_body, "a", Cursor.NotAllowed);
        a.SetAttribute("href", "next.html");

        Assert.Equal(CursorKind.NotAllowed, Page.CursorOf(AddText(a, "disabled")));
    }

    [Fact]
    public void Nothing_under_the_pointer_or_an_unstyled_element_shows_the_default_cursor()
    {
        Assert.Equal(CursorKind.Default, Page.CursorOf(null));
        Assert.Equal(CursorKind.Default, Page.CursorOf(_document.CreateElement("div")));
    }

    [Fact]
    public void Every_css_cursor_but_auto_has_a_cursor_kind()
    {
        var div = Add(_body, "div", Cursor.Auto);
        foreach (var cursor in Enum.GetValues<Cursor>().Where(c => c != Cursor.Auto))
        {
            div.StyleData = new ElementStyle(ComputedStyle.Initial with { Cursor = cursor });

            Assert.Equal(cursor.ToString(), Page.CursorOf(div).ToString());
        }
    }

    private static Element Styled(Document document, string name, Cursor cursor)
    {
        var element = document.CreateElement(name);
        element.StyleData = new ElementStyle(ComputedStyle.Initial with { Cursor = cursor });
        return element;
    }

    private Element Add(Element parent, string name, Cursor cursor)
    {
        var element = Styled(_document, name, cursor);
        parent.AppendChild(element);
        return element;
    }

    private Dom.Text AddText(Element parent, string data)
    {
        var text = _document.CreateTextNode(data);
        parent.AppendChild(text);
        return text;
    }
}
