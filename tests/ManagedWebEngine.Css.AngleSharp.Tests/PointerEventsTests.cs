using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class PointerEventsTests
{
    [Theory]
    [InlineData("pointer-events: none", PointerEvents.None)]
    [InlineData("pointer-events: auto", PointerEvents.Auto)]
    [InlineData("pointer-events: visiblePainted", PointerEvents.Auto)]
    [InlineData("pointer-events: all", PointerEvents.Auto)]
    [InlineData("pointer-events: bogus", PointerEvents.Auto)]
    [InlineData("", PointerEvents.Auto)]
    public void Pointer_events_keywords_compute(string declarations, PointerEvents expected)
    {
        Assert.Equal(expected, StyledDocument.Declarations(declarations).PointerEvents);
    }

    [Fact]
    public void Pointer_events_is_inherited_and_a_descendant_can_turn_it_back_on()
    {
        var page = new StyledDocument();
        var overlay = page.Add("div", ("id", "overlay"));
        var icon = page.Add(overlay, "span");
        var button = page.Add(overlay, "button");
        page.Style("#overlay { pointer-events: none } button { pointer-events: auto }");

        Assert.Equal(PointerEvents.None, StyledDocument.Of(icon).PointerEvents);
        Assert.Equal(PointerEvents.Auto, StyledDocument.Of(button).PointerEvents);
    }
}
