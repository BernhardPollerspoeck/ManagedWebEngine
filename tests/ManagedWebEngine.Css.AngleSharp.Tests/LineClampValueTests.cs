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

    [Theory]
    [InlineData("webkit-box")]
    [InlineData("-moz-box")]
    [InlineData("hidden")]
    [InlineData("0")]
    public void An_invalid_display_value_drops_out_and_keeps_the_fallback_of_the_same_block(string value)
    {
        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false),
            StyledDocument.Declarations("display: inline-block; display: " + value).Display);
    }

    [Fact]
    public void An_important_webkit_box_is_kept()
    {
        Assert.True(StyledDocument.Declarations("display: -webkit-box !important").Display.WebkitBox);
    }

    [Fact]
    public void A_webkit_box_fallback_is_kept_after_an_unknown_prefixed_box()
    {
        Assert.True(StyledDocument.Declarations("display: -webkit-box; display: -moz-box").Display.WebkitBox);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("auto")]
    [InlineData("0")]
    [InlineData("-moz-box")]
    public void An_invalid_display_value_does_not_win_the_cascade_over_the_user_agent_block(string value)
    {
        var page = new StyledDocument();
        var div = page.Add("div", ("class", "box"));
        page.Style(".box { display: " + value + " }");

        Assert.Equal(DisplayOutside.Block, StyledDocument.Of(div).Display.Outside);
    }

    [Theory]
    [InlineData("-webkit-box", true)]
    [InlineData("-webkit-inline-box", true)]
    [InlineData("hidden", false)]
    [InlineData("webkit-box", false)]
    public void Supports_knows_the_legacy_display_values(string value, bool supported)
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@supports (display: " + value + ") { p { color: red } }");

        Assert.Equal(supported, StyledDocument.Of(p).Color == new ManagedWebEngine.Primitives.Color(255, 0, 0, 255));
    }
}
