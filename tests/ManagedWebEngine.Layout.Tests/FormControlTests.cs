using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Form control widgets (#1155) with the fixed-advance font: 8px per character and a 16px line at 16px.</summary>
public sealed class FormControlTests
{
    // Like the UA sheet: an inline-block with a 1px border and 1px/2px padding.
    private static readonly ComputedStyle ControlStyle = InlineBlockStyle with
    {
        BorderTopWidth = 1, BorderRightWidth = 1, BorderBottomWidth = 1, BorderLeftWidth = 1,
        BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid,
        BorderBottomStyle = BorderStyle.Solid, BorderLeftStyle = BorderStyle.Solid,
        PaddingTop = new LengthPercentage(1, false), PaddingBottom = new LengthPercentage(1, false),
        PaddingLeft = new LengthPercentage(2, false), PaddingRight = new LengthPercentage(2, false),
    };

    private static readonly ComputedStyle BareControlStyle = InlineBlockStyle;

    [Fact]
    public void A_text_input_is_size_characters_wide_and_one_line_high()
    {
        var page = new LayoutHarness();
        var input = Control(page, "input", ControlStyle, ("size", "10"), ("value", "abc"));

        var box = page.Layout().BoxOf(input);

        Assert.Equal(10 * 8 + 4 + 2, box.Width);
        Assert.Equal(16 + 2 + 2, box.Height);
    }

    [Fact]
    public void A_text_input_without_size_is_twenty_characters_wide_and_keeps_its_height_when_empty()
    {
        var page = new LayoutHarness();
        var input = Control(page, "input", BareControlStyle);

        var box = page.Layout().BoxOf(input);

        Assert.Equal(20 * 8, box.Width);
        Assert.Equal(16, box.Height);
    }

    [Fact]
    public void Size_under_border_box_sizing_counts_the_content_and_an_author_width_wins()
    {
        var page = new LayoutHarness();
        var borderBox = Control(page, "input", ControlStyle with { BoxSizing = BoxSizing.BorderBox }, ("size", "5"));
        var styled = Control(page, "input", ControlStyle with { Width = Px(100) }, ("size", "5"));

        var tree = page.Layout();

        Assert.Equal(5 * 8 + 4 + 2, tree.BoxOf(borderBox).Width);
        Assert.Equal(100 + 4 + 2, tree.BoxOf(styled).Width);
    }

    [Fact]
    public void A_textarea_is_cols_characters_wide_and_rows_lines_high()
    {
        var page = new LayoutHarness();
        var textarea = Control(page, "textarea", BareControlStyle, ("cols", "5"), ("rows", "3"));
        page.AddText(textarea, "hello");

        var box = page.Layout().BoxOf(textarea);

        Assert.Equal(5 * 8, box.Width);
        Assert.Equal(3 * 16, box.Height);
    }

    [Fact]
    public void A_textarea_without_cols_and_rows_is_twenty_by_two()
    {
        var page = new LayoutHarness();
        var textarea = Control(page, "textarea", BareControlStyle);

        var box = page.Layout().BoxOf(textarea);

        Assert.Equal(20 * 8, box.Width);
        Assert.Equal(2 * 16, box.Height);
    }

    [Fact]
    public void Inputs_in_a_line_sit_on_the_text_baseline()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "Name ");
        Control(page, "input", ControlStyle, ("value", "x"), ("size", "4"), p);
        page.AddText(p, " ");
        Control(page, "input", ControlStyle, ("type", "submit"), p);

        var tree = page.Layout();
        var texts = tree.Texts();

        var name = texts.Single(t => FragmentQueries.TextOf(t).StartsWith('N'));
        var value = texts.Single(t => FragmentQueries.TextOf(t) == "x");
        var label = texts.Single(t => FragmentQueries.TextOf(t) == "Submit");
        Assert.Equal(name.Y, value.Y);
        Assert.Equal(name.Y, label.Y);
    }

    [Fact]
    public void Value_placeholder_password_and_button_labels_are_the_generated_text()
    {
        var page = new LayoutHarness();
        Control(page, "input", BareControlStyle, ("value", "v"));
        Control(page, "input", BareControlStyle, ("placeholder", "hint"));
        Control(page, "input", BareControlStyle, ("type", "password"), ("value", "abc"));
        Control(page, "input", BareControlStyle, ("type", "reset"));
        Control(page, "input", BareControlStyle, ("type", "button"), ("value", "Go"));

        var texts = page.Layout().Texts().Select(FragmentQueries.TextOf).Where(t => t.Trim().Length > 0).ToList();

        Assert.Equal(["v", "hint", "•••", "Reset", "Go"], texts);
    }

    [Fact]
    public void The_form_state_value_replaces_the_attribute_and_a_password_state_is_masked()
    {
        var page = new LayoutHarness();
        var text = Control(page, "input", BareControlStyle, ("value", "attribute"));
        var password = Control(page, "input", BareControlStyle, ("type", "password"), ("value", "abc"));
        var textarea = Control(page, "textarea", BareControlStyle);
        text.GetOrCreateFormState("attribute").SetValue("typed", 5);
        password.GetOrCreateFormState("abc").SetValue("secret", 6);
        textarea.GetOrCreateFormState(string.Empty).SetValue("note", 4);

        var texts = page.Layout().Texts().Select(FragmentQueries.TextOf).Where(t => t.Trim().Length > 0).ToList();

        Assert.Equal(["typed", "••••••", "note"], texts);
    }

    [Fact]
    public void A_value_wider_than_the_field_scrolls_so_the_caret_at_its_end_stays_visible()
    {
        var page = new LayoutHarness();
        var input = Control(page, "input", BareControlStyle, ("size", "5"));
        var state = input.GetOrCreateFormState(string.Empty);
        state.SetValue("abcdefghij", 10);

        var tree = page.Layout();
        var box = tree.BoxOf(input);
        var text = tree.Texts().Single(t => FragmentQueries.TextOf(t) == "abcdefghij");

        // Ten characters of 8 px in a 40 px field: shifted left so the caret (1 px) at the end fits.
        Assert.Equal(10 * 8 + 1 - 5 * 8, state.ScrollLeft);
        Assert.Equal(box.X - state.ScrollLeft, text.X);

        state.Select(0, 0);
        page.Layout();
        Assert.Equal(0, state.ScrollLeft);
    }

    [Fact]
    public void Hidden_inputs_generate_no_box()
    {
        var page = new LayoutHarness();
        Control(page, "input", InlineBlockStyle, ("type", "Hidden"), ("value", "secret"));

        var body = page.BuildBoxes().Children[0].Children[0];

        Assert.Empty(body.Children);
    }

    [Fact]
    public void A_select_shows_the_selected_option_and_is_as_wide_as_its_widest_option_plus_the_arrow()
    {
        var page = new LayoutHarness();
        var select = Control(page, "select", BareControlStyle);
        Option(page, select, "one");
        Option(page, select, "three", selected: true);
        Option(page, select, "longest");

        var tree = page.Layout();

        Assert.Equal(7 * 8 + 16, tree.BoxOf(select).Width);
        Assert.Equal("three", FragmentQueries.TextOf(Assert.Single(tree.Texts())));
    }

    [Fact]
    public void A_select_with_appearance_none_has_no_arrow_space()
    {
        var page = new LayoutHarness();
        var select = Control(page, "select", BareControlStyle with { Appearance = Appearance.None });
        Option(page, select, "first");

        var tree = page.Layout();

        Assert.Equal(5 * 8, tree.BoxOf(select).Width);
        Assert.Equal("first", FragmentQueries.TextOf(Assert.Single(tree.Texts())));
    }

    [Fact]
    public void A_multiple_select_is_a_list_box_of_size_rows()
    {
        var page = new LayoutHarness();
        var select = Control(page, "select", BareControlStyle, ("multiple", ""), ("size", "3"));
        foreach (var name in new[] { "a", "b", "c", "d" })
        {
            Option(page, select, name);
        }

        var tree = page.Layout();

        Assert.Equal(3 * 16, tree.BoxOf(select).Height);
        Assert.Equal(["a", "b", "c", "d"], tree.Texts().Select(FragmentQueries.TextOf));
    }

    [Fact]
    public void The_legend_sits_in_the_top_border_and_pushes_the_fieldset_content_down()
    {
        var page = new LayoutHarness();
        var fieldsetStyle = BlockStyle with
        {
            BorderTopWidth = 2, BorderRightWidth = 2, BorderBottomWidth = 2, BorderLeftWidth = 2,
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid,
            BorderBottomStyle = BorderStyle.Solid, BorderLeftStyle = BorderStyle.Solid,
            PaddingTop = new LengthPercentage(10, false), PaddingBottom = new LengthPercentage(10, false),
            PaddingLeft = new LengthPercentage(10, false), PaddingRight = new LengthPercentage(10, false),
        };
        var fieldset = page.Add(page.Body, "fieldset", fieldsetStyle);
        var legend = page.Add(fieldset, "legend", BlockStyle);
        page.AddText(legend, "Title");
        var content = page.Add(fieldset, "div", BlockStyle);
        page.AddText(content, "x");

        var tree = page.Layout();
        var box = tree.BoxOf(fieldset);
        var legendBox = tree.BoxOf(legend);
        var contentBox = tree.BoxOf(content);

        Assert.Equal(5 * 8, legendBox.Width);
        Assert.Equal(box.X + 2 + 10, legendBox.X);
        Assert.Equal(box.Y, legendBox.Y);
        Assert.Equal(box.Y + 16 + 10, contentBox.Y);
        Assert.Equal(16 + 10 + 16 + 10 + 2, box.Height);
    }

    [Fact]
    public void A_short_legend_is_centred_on_a_thick_top_border()
    {
        var page = new LayoutHarness();
        var fieldset = page.Add(page.Body, "fieldset", BlockStyle with { BorderTopWidth = 24, BorderTopStyle = BorderStyle.Solid });
        var legend = page.Add(fieldset, "legend", BlockStyle);
        page.AddText(legend, "L");
        var content = page.Add(fieldset, "div", BlockStyle);
        page.AddText(content, "x");

        var tree = page.Layout();
        var box = tree.BoxOf(fieldset);

        Assert.Equal(box.Y + 4, tree.BoxOf(legend).Y);
        Assert.Equal(box.Y + 24, tree.BoxOf(content).Y);
        Assert.Equal(24 + 16, box.Height);
    }

    [Fact]
    public void Checked_checkboxes_get_a_check_mark_radios_a_dot_and_appearance_none_neither()
    {
        var page = new LayoutHarness();
        var square = ControlStyle with { Width = Px(13), Height = Px(13), BoxSizing = BoxSizing.BorderBox };
        Control(page, "input", square, ("type", "checkbox"), ("checked", ""));
        Control(page, "input", square, ("type", "checkbox"));
        Control(page, "input", square, ("type", "radio"), ("checked", ""));
        Control(page, "input", square with { Appearance = Appearance.None }, ("type", "checkbox"), ("checked", ""));

        var items = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items;

        Assert.Equal(2, items.OfType<DrawLine>().Count());
        Assert.Single(items.OfType<FillRoundedRect>());
    }

    [Fact]
    public void The_fieldset_top_border_leaves_a_gap_behind_the_legend()
    {
        var page = new LayoutHarness();
        var fieldset = page.Add(page.Body, "fieldset", BlockStyle with
        {
            BorderTopWidth = 2, BorderBottomWidth = 2, BorderTopStyle = BorderStyle.Solid, BorderBottomStyle = BorderStyle.Solid,
            PaddingLeft = new LengthPercentage(10, false),
        });
        var legend = page.Add(fieldset, "legend", BlockStyle);
        page.AddText(legend, "Title");

        var items = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items;

        var tops = items.OfType<DrawBorder>().Where(b => b.Widths.Top > 0).ToList();
        Assert.Equal(2, tops.Count);
        Assert.Equal(5 * 8, tops[1].Rect.X - (tops[0].Rect.X + tops[0].Rect.Width));
        // The border line runs through the middle of the 16px legend.
        Assert.All(tops, b => Assert.Equal(8, b.Rect.Y + b.Widths.Top / 2));
    }

    [Theory]
    [InlineData("0.5", null, null, null, 0.5f, 0)]
    [InlineData("0.9", null, "0.7", null, 0.9f, 1)]
    [InlineData("0.9", "0.6", "0.7", null, 0.9f, 2)]
    [InlineData("0.65", "0.6", "0.7", "0.2", 0.65f, 1)]
    [InlineData("0.1", "0.3", null, "0.2", 0.1f, 0)]
    [InlineData("+0.5", null, null, null, 0f, 0)]
    public void A_meter_fills_its_fraction_in_the_colour_of_its_region(string value, string? low, string? high, string? optimum,
        float fraction, int region)
    {
        // The meter (#1607): the value's share of min to max and the gauge region of HTML 4.10.14; a leading plus is no number.
        var page = new LayoutHarness();
        var attributes = new List<(string, string)> { ("value", value) };
        foreach (var (name, attribute) in new[] { ("low", low), ("high", high), ("optimum", optimum) })
        {
            if (attribute is not null)
            {
                attributes.Add((name, attribute));
            }
        }
        var meter = Control(page, "meter", BareControlStyle, [.. attributes]);

        Assert.Equal((fraction, region), FormControlPainter.MeterGauge(meter));
    }

    [Fact]
    public void A_meter_paints_the_rounded_widget_with_appearance_auto_and_flat_bars_with_none()
    {
        var page = new LayoutHarness();
        var style = BareControlStyle with { Width = Px(80), Height = Px(16) };
        Control(page, "meter", style, ("value", "0.5"));
        Control(page, "meter", style with { Appearance = Appearance.None }, ("value", "0.5"));

        var items = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items;

        // Border, track and value of the widget; bar and value of the plain meter, the value half as wide as the bar.
        Assert.Equal(3, items.OfType<FillRoundedRect>().Count());
        var bars = items.OfType<FillRect>().Where(r => r.Rect.Height == 16).ToList();
        Assert.Equal(2, bars.Count);
        Assert.Equal(bars[0].Rect.Width / 2, bars[1].Rect.Width);
    }

    [Fact]
    public void A_right_to_left_meter_fills_from_the_right()
    {
        var page = new LayoutHarness();
        Control(page, "meter", BareControlStyle with { Width = Px(80), Height = Px(16), Appearance = Appearance.None, Direction = Direction.Rtl },
            ("value", "0.25"));

        var items = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items;

        var bars = items.OfType<FillRect>().Where(r => r.Rect.Height == 16).ToList();
        Assert.Equal(2, bars.Count);
        Assert.Equal(20, bars[1].Rect.Width);
        Assert.Equal(bars[0].Rect.X + bars[0].Rect.Width, bars[1].Rect.X + bars[1].Rect.Width);
    }

    private static Dom.Element Control(LayoutHarness page, string tag, ComputedStyle style, params (string Name, string Value)[] attributes) =>
        Control(page, tag, style, attributes, page.Body);

    private static Dom.Element Control(LayoutHarness page, string tag, ComputedStyle style, (string Name, string Value) a,
        (string Name, string Value) b, Dom.Node parent) => Control(page, tag, style, [a, b], parent);

    private static Dom.Element Control(LayoutHarness page, string tag, ComputedStyle style, (string Name, string Value) a, Dom.Node parent) =>
        Control(page, tag, style, [a], parent);

    private static Dom.Element Control(LayoutHarness page, string tag, ComputedStyle style, (string Name, string Value)[] attributes, Dom.Node parent)
    {
        var element = page.Add(parent, tag, style);
        foreach (var (name, value) in attributes)
        {
            element.SetAttribute(name, value);
        }

        return element;
    }

    private static void Option(LayoutHarness page, Dom.Element select, string text, bool selected = false)
    {
        var option = page.Add(select, "option", BlockStyle);
        page.AddText(option, text);
        if (selected)
        {
            option.SetAttribute("selected", "");
        }
    }
}
