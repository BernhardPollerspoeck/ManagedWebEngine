using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class UserAgentDefaultsTests
{
    private static readonly Display Block = new(DisplayOutside.Block, DisplayInside.Flow, false);

    [Fact]
    public void Body_is_a_block_with_an_8px_margin_and_head_is_not_displayed()
    {
        var page = new StyledDocument().Style();

        Assert.Equal(Block, StyledDocument.Of(page.Body).Display);
        Assert.Equal(new LengthPercentageAuto(8, LengthKind.Length), StyledDocument.Of(page.Body).MarginLeft);
        Assert.Equal(Display.None, StyledDocument.Of(page.Html.FirstElementChild!).Display);
    }

    [Fact]
    public void H1_is_a_bold_block_twice_the_font_size_with_067em_margins()
    {
        var page = new StyledDocument();
        var h1 = page.Add("h1");
        page.Style();

        var style = StyledDocument.Of(h1);
        Assert.Equal(Block, style.Display);
        Assert.Equal(32, style.FontSize);
        Assert.Equal(700, style.FontWeight);
        Assert.Equal(32 * 0.67f, style.MarginTop.Value, 3);
        Assert.Equal(LengthKind.Length, style.MarginBottom.Kind);
    }

    [Fact]
    public void P_is_a_block_with_1em_vertical_margins()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style();

        Assert.Equal(Block, StyledDocument.Of(p).Display);
        Assert.Equal(new LengthPercentageAuto(16, LengthKind.Length), StyledDocument.Of(p).MarginTop);
        Assert.Equal(new LengthPercentageAuto(16, LengthKind.Length), StyledDocument.Of(p).MarginBottom);
    }

    [Fact]
    public void Ul_has_40px_padding_and_disc_items_nested_ul_circle_and_ol_decimal()
    {
        var page = new StyledDocument();
        var ul = page.Add("ul");
        var li = page.Add(ul, "li");
        var nested = page.Add(li, "ul");
        var ol = page.Add("ol");
        page.Style();

        Assert.Equal(new LengthPercentage(40, false), StyledDocument.Of(ul).PaddingLeft);
        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Flow, true), StyledDocument.Of(li).Display);
        Assert.Equal(ListStyleType.Disc, StyledDocument.Of(li).ListStyleType);
        Assert.Equal(ListStyleType.Circle, StyledDocument.Of(nested).ListStyleType);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), StyledDocument.Of(nested).MarginTop);
        Assert.Equal(ListStyleType.Decimal, StyledDocument.Of(ol).ListStyleType);
    }

    [Fact]
    public void Link_is_blue_and_underlined_and_an_a_without_href_is_not()
    {
        var page = new StyledDocument();
        var link = page.Add("a", ("href", "/next"));
        var anchor = page.Add("a");
        page.Style();

        Assert.Equal(new Color(0, 0, 0xEE, 255), StyledDocument.Of(link).Color);
        Assert.Equal(TextDecorationLine.Underline, StyledDocument.Of(link).TextDecorationLine);
        Assert.Equal(new Color(0, 0, 0xEE, 255), StyledDocument.Of(link).TextDecorationColor);
        Assert.Equal(TextDecorationLine.None, StyledDocument.Of(anchor).TextDecorationLine);
    }

    [Fact]
    public void Table_and_its_parts()
    {
        var page = new StyledDocument();
        var table = page.Add("table");
        var tbody = page.Add(table, "tbody");
        var tr = page.Add(tbody, "tr");
        var td = page.Add(tr, "td", ("colspan", "2"));
        var th = page.Add(tr, "th");
        page.Style();

        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Table, false), StyledDocument.Of(table).Display);
        Assert.Equal(2, StyledDocument.Of(table).BorderSpacingHorizontal);
        Assert.Equal(BorderCollapse.Separate, StyledDocument.Of(table).BorderCollapse);
        Assert.Equal(DisplayOutside.TableRowGroup, StyledDocument.Of(tbody).Display.Outside);
        Assert.Equal(DisplayOutside.TableRow, StyledDocument.Of(tr).Display.Outside);
        Assert.Equal(DisplayOutside.TableCell, StyledDocument.Of(td).Display.Outside);
        Assert.Equal(new LengthPercentage(1, false), StyledDocument.Of(td).PaddingTop);
        Assert.Equal(VerticalAlignKind.Middle, StyledDocument.Of(td).VerticalAlign.Kind);
        Assert.Equal(2, StyledDocument.Of(td).ColumnSpan);
        Assert.Equal(700, StyledDocument.Of(th).FontWeight);
        Assert.Equal(TextAlign.Center, StyledDocument.Of(th).TextAlign);
    }

    [Fact]
    public void B_and_strong_are_bolder()
    {
        var page = new StyledDocument();
        var b = page.Add("b");
        var strong = page.Add("strong");
        var inner = page.Add(strong, "b");
        page.Style();

        Assert.Equal(700, StyledDocument.Of(b).FontWeight);
        Assert.Equal(700, StyledDocument.Of(strong).FontWeight);
        Assert.Equal(900, StyledDocument.Of(inner).FontWeight);
        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.Flow, false), StyledDocument.Of(b).Display);
    }

    [Fact]
    public void Hidden_attribute_and_pre()
    {
        var page = new StyledDocument();
        var hidden = page.Add("div", ("hidden", ""));
        var pre = page.Add("pre");
        page.Style();

        Assert.Equal(Display.None, StyledDocument.Of(hidden).Display);
        Assert.Equal(WhiteSpaceCollapse.Preserve, StyledDocument.Of(pre).WhiteSpaceCollapse);
        Assert.Equal(TextWrapMode.NoWrap, StyledDocument.Of(pre).TextWrapMode);
        Assert.Equal(["monospace"], StyledDocument.Of(pre).FontFamily);
    }

    [Fact]
    public void Root_is_blockified()
    {
        var page = new StyledDocument().Style("html { display: inline }");

        Assert.Equal(DisplayOutside.Block, StyledDocument.Of(page.Html).Display.Outside);
    }

    [Fact]
    public void Dir_attribute_sets_the_direction_and_isolates_and_bdo_overrides()
    {
        var page = new StyledDocument();
        var rtl = page.Add("p", ("dir", "rtl"));
        var inner = page.Add(rtl, "span");
        var ltr = page.Add("span", ("dir", "ltr"));
        var bdi = page.Add("bdi");
        var bdo = page.Add("bdo", ("dir", "rtl"));
        var auto = page.Add("span", ("dir", "auto"));
        page.Style();

        Assert.Equal(Direction.Rtl, StyledDocument.Of(rtl).Direction);
        Assert.Equal(UnicodeBidi.Isolate, StyledDocument.Of(rtl).UnicodeBidi);
        Assert.Equal(Direction.Rtl, StyledDocument.Of(inner).Direction);
        Assert.Equal(UnicodeBidi.Normal, StyledDocument.Of(inner).UnicodeBidi);
        Assert.Equal(Direction.Ltr, StyledDocument.Of(ltr).Direction);
        Assert.Equal(UnicodeBidi.Isolate, StyledDocument.Of(ltr).UnicodeBidi);
        Assert.Equal(UnicodeBidi.Plaintext, StyledDocument.Of(bdi).UnicodeBidi);
        Assert.Equal(Direction.Rtl, StyledDocument.Of(bdo).Direction);
        Assert.Equal(UnicodeBidi.IsolateOverride, StyledDocument.Of(bdo).UnicodeBidi);
        Assert.Equal(UnicodeBidi.Plaintext, StyledDocument.Of(auto).UnicodeBidi);
    }

    [Fact]
    public void Unicode_bidi_takes_its_keywords_and_is_not_inherited()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("id", "o"));
        var child = page.Add(outer, "span");
        page.Style("#o { unicode-bidi: bidi-override; direction: rtl }");

        Assert.Equal(UnicodeBidi.BidiOverride, StyledDocument.Of(outer).UnicodeBidi);
        Assert.Equal(UnicodeBidi.Normal, StyledDocument.Of(child).UnicodeBidi);
        Assert.Equal(Direction.Rtl, StyledDocument.Of(child).Direction);
    }

    [Fact]
    public void Form_controls_are_bordered_inline_blocks_with_the_widget_appearance_and_hidden_inputs_generate_nothing()
    {
        var page = new StyledDocument();
        var text = page.Add("input");
        var hidden = page.Add("input", ("type", "hidden"));
        var checkbox = page.Add("input", ("type", "checkbox"));
        var select = page.Add("select");
        var button = page.Add("button");
        page.Style();

        var inlineBlock = new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false);
        Assert.Equal(inlineBlock, StyledDocument.Of(text).Display);
        Assert.Equal(inlineBlock, StyledDocument.Of(select).Display);
        Assert.Equal(inlineBlock, StyledDocument.Of(button).Display);
        Assert.Equal(Appearance.Auto, StyledDocument.Of(text).Appearance);
        Assert.Equal(1, StyledDocument.Of(text).BorderTopWidth);
        Assert.Equal(BorderStyle.Solid, StyledDocument.Of(text).BorderTopStyle);
        Assert.Equal(13.333f, StyledDocument.Of(text).FontSize, 3);
        Assert.Equal(Display.None, StyledDocument.Of(hidden).Display);
        Assert.Equal(new LengthPercentageAuto(13, LengthKind.Length), StyledDocument.Of(checkbox).Width);
        Assert.Equal(BoxSizing.BorderBox, StyledDocument.Of(checkbox).BoxSizing);
    }

    [Fact]
    public void Appearance_none_from_an_author_sheet_drops_the_widget_look()
    {
        var page = new StyledDocument();
        var input = page.Add("input", ("type", "checkbox"));
        page.Style("input { appearance: none; }");

        Assert.Equal(Appearance.None, StyledDocument.Of(input).Appearance);
    }

    [Fact]
    public void Audio_without_controls_is_not_displayed_audio_with_controls_is_300_by_54_and_video_fits_contain()
    {
        var page = new StyledDocument();
        var hidden = page.Add("audio");
        var shown = page.Add("audio", ("controls", ""));
        var video = page.Add("video");
        page.Style();

        Assert.Equal(Display.None, StyledDocument.Of(hidden).Display);
        Assert.NotEqual(Display.None, StyledDocument.Of(shown).Display);
        Assert.Equal(new LengthPercentageAuto(300, LengthKind.Length), StyledDocument.Of(shown).Width);
        Assert.Equal(new LengthPercentageAuto(54, LengthKind.Length), StyledDocument.Of(shown).Height);
        Assert.Equal(ObjectFit.Contain, StyledDocument.Of(video).ObjectFit);
    }
}
