using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// Bidi in inline layout: levels per paragraph, runs split by level and shaped in their direction, lines reordered (L2),
/// start/end alignment. The fixed-advance shaper puts the glyphs of right-to-left runs in visual order, so the text of
/// the fragments read from left to right is the visual line.
/// </summary>
public sealed class BidiLayoutTests
{
    private static readonly ComputedStyle Rtl = BlockStyle with { Direction = Direction.Rtl };

    [Fact]
    public void A_right_to_left_paragraph_reads_from_the_right_and_aligns_right()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", Rtl with { Width = Px(200) });
        page.AddText(p, "אבג דה");

        var tree = page.Layout();

        var text = Assert.Single(tree.Texts());
        Assert.Equal("הד גבא", FragmentQueries.TextOf(text));
        Assert.Equal(200 - 6 * 8, text.X);
    }

    [Fact]
    public void Mixed_text_with_numbers_keeps_the_numbers_left_to_right_inside_the_hebrew_run()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "ab אב 12 גד cd");

        var tree = page.Layout();

        Assert.Equal("ab דג 12 בא cd", VisualLine(tree));
    }

    [Fact]
    public void A_right_to_left_paragraph_puts_an_english_phrase_in_one_left_to_right_run()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", Rtl);
        page.AddText(p, "אב cd 34 ef גד.");

        var tree = page.Layout();

        Assert.Equal(".דג cd 34 ef בא", VisualLine(tree));
    }

    [Fact]
    public void Bdo_overrides_the_direction_of_its_letters()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "ab ");
        var bdo = page.Add(p, "bdo", InlineStyle with { Direction = Direction.Rtl, UnicodeBidi = UnicodeBidi.IsolateOverride });
        page.AddText(bdo, "cde");
        page.AddText(p, " fg");

        var tree = page.Layout();

        Assert.Equal("ab edc fg", VisualLine(tree));
        Assert.Equal(3 * 8, tree.BoxOf(bdo).X);
    }

    [Theory]
    [InlineData(UnicodeBidi.Normal, "12 בא")]
    [InlineData(UnicodeBidi.Isolate, "בא 12")]
    public void Unicode_bidi_isolate_keeps_the_numbers_after_the_span_out_of_its_run(UnicodeBidi unicodeBidi, string expected)
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        var span = page.Add(p, "span", InlineStyle with { Direction = Direction.Rtl, UnicodeBidi = unicodeBidi });
        page.AddText(span, "אב");
        page.AddText(p, " 12");

        var tree = page.Layout();

        Assert.Equal(expected, VisualLine(tree));
    }

    [Theory]
    [InlineData(Direction.Ltr, TextAlign.Start, 0)]
    [InlineData(Direction.Ltr, TextAlign.End, 176)]
    [InlineData(Direction.Rtl, TextAlign.Start, 176)]
    [InlineData(Direction.Rtl, TextAlign.End, 0)]
    [InlineData(Direction.Rtl, TextAlign.Justify, 176)]
    [InlineData(Direction.Rtl, TextAlign.Left, 0)]
    public void Start_and_end_alignment_follow_the_direction(Direction direction, TextAlign align, float x)
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(200), Direction = direction, TextAlign = align });
        page.AddText(p, "abc");

        var tree = page.Layout();

        Assert.Equal(x, Assert.Single(tree.Texts()).X);
    }

    [Fact]
    public void An_inline_box_in_right_to_left_text_moves_with_its_content()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", Rtl with { Width = Px(200) });
        page.AddText(p, "אב ");
        var b = page.Add(p, "b", InlineStyle with { Direction = Direction.Rtl });
        page.AddText(b, "גד");
        page.AddText(p, " הו");

        var tree = page.Layout();

        // Visual line "וה דג בא", right-aligned: 8 characters end at 200, the box holds the 4th and 5th from the left.
        Assert.Equal("וה דג בא", VisualLine(tree));
        Assert.Equal(200 - 8 * 8 + 3 * 8, tree.BoxOf(b).X);
        Assert.Equal(16, tree.BoxOf(b).Width);
    }

    [Theory]
    [InlineData(UnicodeBidi.IsolateOverride, "cba", "fed")]
    [InlineData(UnicodeBidi.Isolate, "גבא", "וה 12")]
    public void A_forced_break_keeps_the_embedding_of_the_open_inline_box_on_the_next_line(UnicodeBidi unicodeBidi, string first,
        string second)
    {
        // #1607: a br ends the bidi paragraph, and the box's isolate or override opens again after it.
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        var span = page.Add(p, "span", InlineStyle with { Direction = Direction.Rtl, UnicodeBidi = unicodeBidi });
        page.AddText(span, unicodeBidi == UnicodeBidi.Isolate ? "אבג" : "abc");
        page.Add(span, "br", InlineStyle);
        page.AddText(span, unicodeBidi == UnicodeBidi.Isolate ? "12 הו" : "def");

        var tree = page.Layout();

        var lines = tree.Texts().GroupBy(t => t.Y).OrderBy(g => g.Key)
            .Select(g => string.Concat(g.OrderBy(t => t.X).Select(FragmentQueries.TextOf))).ToList();
        Assert.Equal([first, second], lines);
    }

    private static string VisualLine(FragmentTree tree) =>
        string.Concat(tree.Texts().OrderBy(t => t.X).Select(FragmentQueries.TextOf));
}
