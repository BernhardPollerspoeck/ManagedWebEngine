using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class DetailsStyleTests
{
    [Fact]
    public void The_summary_of_a_details_element_is_a_list_item_with_a_disclosure_marker_inside()
    {
        var page = new StyledDocument();
        var closed = page.Add("details");
        var closedSummary = page.Add(closed, "summary");
        var open = page.Add("details", ("open", ""));
        var openSummary = page.Add(open, "summary");
        var second = page.Add(open, "summary");
        page.Style("");

        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Flow, false), StyledDocument.Of(closed).Display);
        Assert.True(StyledDocument.Of(closedSummary).Display.ListItem);
        Assert.Equal(ListStyleType.DisclosureClosed, StyledDocument.Of(closedSummary).ListStyleType);
        Assert.Equal(ListStylePosition.Inside, StyledDocument.Of(closedSummary).ListStylePosition);
        Assert.Equal(ListStyleType.DisclosureOpen, StyledDocument.Of(openSummary).ListStyleType);
        Assert.False(StyledDocument.Of(second).Display.ListItem);
    }
}
