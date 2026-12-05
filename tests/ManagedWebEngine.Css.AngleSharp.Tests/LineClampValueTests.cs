using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

// line-clamp, -webkit-line-clamp, -webkit-box-orient and display: -webkit-box (ticket #1291).
public sealed class LineClampValueTests
{
    [Fact]
    public void Legacy_clamp_applies_on_a_vertical_webkit_box()
    {
        var style = StyledDocument.Declarations("display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 3; overflow: hidden");

        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false, WebkitBox: true), style.Display);
        Assert.Equal(BoxOrient.Vertical, style.WebkitBoxOrient);
        Assert.Equal(3, style.WebkitLineClamp);
        Assert.Null(style.LineClamp);
        Assert.Equal(3, style.EffectiveLineClamp);
    }

    [Fact]
    public void Webkit_inline_box_is_an_inline_flow_root()
    {
        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false, WebkitBox: true),
            StyledDocument.Declarations("display: -webkit-inline-box").Display);
    }

    [Theory]
    [InlineData("display: block; -webkit-box-orient: vertical; -webkit-line-clamp: 2")]
    [InlineData("display: -webkit-box; -webkit-line-clamp: 2")]
    [InlineData("display: -webkit-box; -webkit-box-orient: horizontal; -webkit-line-clamp: 2")]
    [InlineData("display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: none")]
    public void Legacy_clamp_needs_a_vertical_webkit_box(string declarations)
    {
        Assert.Null(StyledDocument.Declarations(declarations).EffectiveLineClamp);
    }

    [Theory]
    [InlineData("line-clamp: 2", 2)]
    [InlineData("line-clamp: 1", 1)]
    [InlineData("line-clamp: none", null)]
    [InlineData("line-clamp: 0", null)]
    [InlineData("line-clamp: -1", null)]
    [InlineData("line-clamp: 2.5", null)]
    public void Standard_line_clamp_takes_a_positive_integer_or_none(string declarations, int? lines)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(lines, style.LineClamp);
        Assert.Equal(lines, style.EffectiveLineClamp);
    }

    [Theory]
    [InlineData("-webkit-line-clamp: 0")]
    [InlineData("-webkit-line-clamp: 1.5")]
    [InlineData("-webkit-line-clamp: auto")]
    public void Invalid_webkit_line_clamp_is_dropped(string declarations)
    {
        Assert.Null(StyledDocument.Declarations(declarations).WebkitLineClamp);
    }

    [Fact]
    public void Unprefixed_webkit_box_is_no_display_value()
    {
        var display = StyledDocument.Declarations("display: inline-block; display: webkit-box").Display;

        Assert.False(display.WebkitBox);
    }
}
