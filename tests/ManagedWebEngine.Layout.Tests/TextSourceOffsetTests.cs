using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Text fragments map their rendered characters back to the DOM text (for selection and copying).</summary>
public sealed class TextSourceOffsetTests
{
    [Fact]
    public void Collapsed_white_space_keeps_the_offsets_of_the_source_characters()
    {
        var harness = new LayoutHarness();
        var p = harness.Add(harness.Body, "p", BlockStyle);
        var text = harness.AddText(p, "\n  one \t two  ");

        var fragment = Assert.Single(harness.Layout().All().Select(placed => placed.Fragment).OfType<TextFragment>());

        Assert.Equal(text, fragment.Node);
        Assert.Equal("one two ", fragment.Text);
        Assert.Equal([3, 4, 5, 6, 9, 10, 11, 12, 14], fragment.SourceOffsets);
    }

    [Fact]
    public void Preserved_line_feeds_end_lines_with_a_forced_break_and_split_the_offsets()
    {
        var harness = new LayoutHarness();
        var pre = harness.Add(harness.Body, "pre", BlockStyle with { WhiteSpaceCollapse = WhiteSpaceCollapse.Preserve });
        harness.AddText(pre, "ab\ncd");

        var all = harness.Layout().All().Select(placed => placed.Fragment).ToList();

        var texts = all.OfType<TextFragment>().ToList();
        Assert.Equal(["ab", "cd"], texts.Select(t => t.Text));
        Assert.Equal([0, 1, 2], texts[0].SourceOffsets);
        Assert.Equal([3, 4, 5], texts[1].SourceOffsets);
        Assert.Equal([true, false], all.OfType<LineFragment>().Select(line => line.EndsWithForcedBreak));
    }
}
