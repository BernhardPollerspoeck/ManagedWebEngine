using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class OutlineAndCursorTests
{
    [Fact]
    public void Outline_is_none_by_default()
    {
        var style = StyledDocument.Declarations("color: rgb(1, 2, 3)");

        Assert.Equal(OutlineStyle.None, style.OutlineStyle);
        Assert.Equal(0, style.OutlineWidth);
        Assert.Equal(0, style.OutlineOffset);
        Assert.Equal(new Color(1, 2, 3, 255), style.OutlineColor);
    }

    [Theory]
    [InlineData("solid", OutlineStyle.Solid)]
    [InlineData("dashed", OutlineStyle.Dashed)]
    [InlineData("dotted", OutlineStyle.Dotted)]
    [InlineData("double", OutlineStyle.Double)]
    [InlineData("groove", OutlineStyle.Groove)]
    [InlineData("ridge", OutlineStyle.Ridge)]
    [InlineData("inset", OutlineStyle.Inset)]
    [InlineData("outset", OutlineStyle.Outset)]
    [InlineData("auto", OutlineStyle.Auto)]
    public void Every_outline_style_computes_from_the_shorthand(string keyword, OutlineStyle expected)
    {
        var style = StyledDocument.Declarations($"outline: 4px {keyword} rgb(10, 20, 30)");

        Assert.Equal(expected, style.OutlineStyle);
        Assert.Equal(4, style.OutlineWidth);
        Assert.Equal(new Color(10, 20, 30, 255), style.OutlineColor);
    }

    [Fact]
    public void Shorthand_without_width_and_color_uses_medium_and_currentcolor()
    {
        var style = StyledDocument.Declarations("color: rgb(200, 0, 0); outline: dashed");

        Assert.Equal(3, style.OutlineWidth);
        Assert.Equal(new Color(200, 0, 0, 255), style.OutlineColor);
    }

    [Fact]
    public void Longhands_compute_keywords_and_lengths_to_px()
    {
        var style = StyledDocument.Declarations("outline-style: solid; outline-width: thick; outline-color: blue; outline-offset: 0.5em");

        Assert.Equal(5, style.OutlineWidth);
        Assert.Equal(new Color(0, 0, 255, 255), style.OutlineColor);
        Assert.Equal(8, style.OutlineOffset);
    }

    [Fact]
    public void Outline_offset_may_be_negative()
    {
        Assert.Equal(-3, StyledDocument.Declarations("outline: 1px solid; outline-offset: -3px").OutlineOffset);
    }

    [Fact]
    public void Outline_width_is_zero_while_the_style_is_none()
    {
        Assert.Equal(0, StyledDocument.Declarations("outline-width: 6px; outline-color: red").OutlineWidth);
    }

    [Fact]
    public void Invert_falls_back_to_currentcolor()
    {
        var style = StyledDocument.Declarations("color: rgb(0, 128, 0); outline: 1px solid invert");

        Assert.Equal(new Color(0, 128, 0, 255), style.OutlineColor);
    }

    [Fact]
    public void Outline_is_not_inherited()
    {
        var page = new StyledDocument();
        var parent = page.Add("div", ("id", "p"));
        var child = page.Add(parent, "span");
        page.Style("#p { outline: 2px solid red; outline-offset: 4px }");

        Assert.Equal(OutlineStyle.None, StyledDocument.Of(child).OutlineStyle);
        Assert.Equal(0, StyledDocument.Of(child).OutlineOffset);
    }

    [Theory]
    [InlineData("auto", Cursor.Auto)]
    [InlineData("default", Cursor.Default)]
    [InlineData("none", Cursor.None)]
    [InlineData("pointer", Cursor.Pointer)]
    [InlineData("text", Cursor.Text)]
    [InlineData("move", Cursor.Move)]
    [InlineData("not-allowed", Cursor.NotAllowed)]
    [InlineData("wait", Cursor.Wait)]
    [InlineData("progress", Cursor.Progress)]
    [InlineData("grab", Cursor.Grab)]
    [InlineData("grabbing", Cursor.Grabbing)]
    [InlineData("help", Cursor.Help)]
    [InlineData("crosshair", Cursor.Crosshair)]
    [InlineData("col-resize", Cursor.ColResize)]
    [InlineData("e-resize", Cursor.EResize)]
    [InlineData("nesw-resize", Cursor.NeswResize)]
    [InlineData("nwse-resize", Cursor.NwseResize)]
    [InlineData("zoom-in", Cursor.ZoomIn)]
    public void Cursor_keywords_compute_to_the_enum(string keyword, Cursor expected)
    {
        Assert.Equal(expected, StyledDocument.Declarations("cursor: " + keyword).Cursor);
    }

    [Fact]
    public void Image_cursors_use_their_fallback_keyword()
    {
        Assert.Equal(Cursor.Pointer, StyledDocument.Declarations("cursor: url(hand.cur), pointer").Cursor);
        Assert.Equal(Cursor.Text, StyledDocument.Declarations("cursor: url(a.cur) 2 3, url(b.png), text").Cursor);
    }

    [Fact]
    public void Cursor_is_inherited()
    {
        var page = new StyledDocument();
        var parent = page.Add("div", ("id", "p"));
        var child = page.Add(parent, "span");
        page.Style("#p { cursor: move }");

        Assert.Equal(Cursor.Move, StyledDocument.Of(child).Cursor);
    }
}
