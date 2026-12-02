using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Form control widgets (#1155): input, select and textarea become atomic block containers (inline-block by the UA sheet)
/// whose content the builder generates (value or placeholder, button label, selected option, options of a list box, the
/// text of a textarea), sized from size, cols, rows and the font when width or height is auto. The marks (check mark, radio
/// dot, select arrow) are painted by the paint phase. Button and fieldset lay out their own content.
/// </summary>
public sealed partial class BoxTreeBuilder
{
    private static readonly Color PlaceholderColor = new(117, 117, 117, 255);
    private static readonly Color DisabledOptionColor = new(109, 109, 109, 255);
    private static readonly Color SelectedOptionColor = new(206, 206, 206, 255);

    // An empty single-line control still has a line, so it has a height and a baseline like a filled one.
    private const string Strut = "​";

    // The default sizes of the HTML standard: size 20 (input), cols 20 and rows 2 (textarea), size 4 (select multiple).
    private const int DefaultInputSize = 20;
    private const int DefaultCols = 20;
    private const int DefaultRows = 2;
    private const int DefaultListBoxSize = 4;

    /// <summary>Adds the boxes of a form control widget; false if the element is none (it is then built as usual).</summary>
    private bool BuildFormControl(Element element, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background, List<Box> output)
    {
        var kind = FormControls.KindOf(element);
        if (kind == FormControlKind.None)
        {
            return false;
        }

        if (kind == FormControlKind.Hidden)
        {
            // A hidden input is never rendered, whatever its display.
            return true;
        }

        // A widget is atomic: its outer display stays, its inside is a new block formatting context.
        var outside = style.Display.Outside == DisplayOutside.Inline ? DisplayOutside.Inline : DisplayOutside.Block;
        var control = style with { Display = new Display(outside, DisplayInside.FlowRoot, false) };
        var children = new List<Box>();
        switch (kind)
        {
            case FormControlKind.TextField:
                control = BuildTextField(element, control, children);
                break;
            case FormControlKind.Button:
                children.Add(SingleLine(control, ButtonLabel(element), null));
                break;
            case FormControlKind.DropDown:
                control = BuildDropDown(element, control, children);
                break;
            case FormControlKind.ListBox:
                control = BuildListBox(element, control, children);
                break;
            case FormControlKind.TextArea:
                control = BuildTextArea(element, control, children);
                break;
        }

        output.Add(CreateBlockContainer(element, control, children, establishesBfc: true, background));
        return true;
    }

    private ComputedStyle BuildTextField(Element element, ComputedStyle control, List<Box> children)
    {
        // The current value of the control's state (#1179), else the value attribute.
        var state = element.FormState;
        var value = state?.Value ?? element.GetAttribute(AttributeNames.Value) ?? string.Empty;
        if (FormControls.InputType(element) == "password")
        {
            value = new string('•', value.Length);
        }

        var placeholder = element.GetAttribute(AttributeNames.Placeholder);
        var line = value.Length == 0 && !string.IsNullOrEmpty(placeholder)
            ? SingleLine(control, placeholder, PlaceholderColor)
            : SingleLine(control, value, null);
        control = WithContentWidth(control, FormControls.PositiveInt(element, AttributeNames.Size, DefaultInputSize) * CharWidth(control));
        if (state is null || ContentWidth(control) is not { } contentWidth || TextWidth(value, line.Style) is var textWidth
            && textWidth <= contentWidth)
        {
            children.Add(line);
            if (state is not null)
            {
                state.ScrollLeft = 0;
            }

            return control;
        }

        // A value wider than the field is clipped and scrolled horizontally so the caret stays inside (and the caret at the
        // end has room); the scroll position is kept while the caret moves inside the visible part.
        var caretX = TextWidth(value[..Math.Min(state.Caret, value.Length)], line.Style);
        var scroll = state.ScrollLeft;
        scroll = Math.Min(scroll, caretX);
        scroll = Math.Max(scroll, caretX + CaretWidth - contentWidth);
        scroll = Math.Clamp(scroll, 0, Math.Max(0, textWidth + CaretWidth - contentWidth));
        state.ScrollLeft = scroll;
        var shifted = new BlockContainerBox(null, ComputedStyle.CreateAnonymous(control,
            new Display(DisplayOutside.Block, DisplayInside.Flow, false)) with { MarginLeft = new LengthPercentageAuto(-scroll, LengthKind.Length) },
            childrenAreInline: true, establishesBfc: false);
        shifted.AppendChild(line);
        children.Add(shifted);
        return control with { OverflowX = Overflow.Clip, OverflowY = Overflow.Clip };
    }

    /// <summary>The width of the caret paint draws in a focused text control, in CSS px.</summary>
    internal const float CaretWidth = 1;

    // The content width of a control whose width is a length (as WithContentWidth makes an auto width); null otherwise.
    private static float? ContentWidth(ComputedStyle style)
    {
        if (style.Width.Kind != LengthKind.Length)
        {
            return null;
        }

        var extras = style.BoxSizing == BoxSizing.BorderBox
            ? FixedPadding(style.PaddingLeft) + FixedPadding(style.PaddingRight) + style.BorderLeftWidth + style.BorderRightWidth
            : 0;
        return Math.Max(0, style.Width.Value - extras);
    }

    private ComputedStyle BuildDropDown(Element element, ComputedStyle control, List<Box> children)
    {
        var options = OptionsOf(element);
        var selected = options.LastOrDefault(o => o.Option.HasAttribute(AttributeNames.Selected)).Option
            ?? options.FirstOrDefault(o => !o.Option.HasAttribute(AttributeNames.Disabled)).Option;
        children.Add(SingleLine(control, selected is null ? string.Empty : OptionText(selected), null));
        var widest = options.Count == 0 ? 0 : options.Max(o => TextWidth(OptionText(o.Option), control));
        // The arrow sits in a square of one em at the end of the content box; without the widget look there is none.
        var arrow = FormControls.HasWidgetLook(control) ? control.FontSize : 0;
        return WithContentWidth(control, widest + arrow);
    }

    private ComputedStyle BuildListBox(Element element, ComputedStyle control, List<Box> children)
    {
        var lineHeight = LineHeight(control);
        var widest = 0f;
        Element? group = null;
        foreach (var (option, optionGroup) in OptionsOf(element, includeGroups: true))
        {
            if (option.LocalName == HtmlNames.Optgroup)
            {
                group = option;
                var label = option.GetAttribute(AttributeNames.Label) ?? string.Empty;
                var groupStyle = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Block, DisplayInside.Flow, false))
                    with { FontWeight = 700, PaddingLeft = new LengthPercentage(2, false) };
                children.Add(OptionRow(groupStyle, label));
                widest = Math.Max(widest, TextWidth(label, groupStyle) + 2);
                continue;
            }

            var indent = optionGroup is not null && optionGroup == group ? control.FontSize : 0;
            var text = OptionText(option);
            var rowStyle = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Block, DisplayInside.Flow, false)) with
            {
                PaddingLeft = new LengthPercentage(2 + indent, false),
                PaddingRight = new LengthPercentage(2, false),
                BackgroundColor = option.HasAttribute(AttributeNames.Selected) ? SelectedOptionColor : default,
                Color = option.HasAttribute(AttributeNames.Disabled) ? DisabledOptionColor : control.Color,
            };
            children.Add(OptionRow(rowStyle, text));
            widest = Math.Max(widest, TextWidth(text, rowStyle) + 4 + indent);
        }

        var rows = FormControls.PositiveInt(element, AttributeNames.Size, element.HasAttribute(AttributeNames.Multiple) ? DefaultListBoxSize : 1);
        // More options than rows are cut off (scrolling is interaction, a later ticket).
        var clipped = control with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden };
        return WithContentHeight(WithContentWidth(clipped, widest), rows * lineHeight);
    }

    private ComputedStyle BuildTextArea(Element element, ComputedStyle control, List<Box> children)
    {
        var text = element.FormState?.Value ?? element.TextContent ?? string.Empty;
        var placeholder = element.GetAttribute(AttributeNames.Placeholder);
        if (text.Length > 0)
        {
            children.Add(new TextBox(null, ComputedStyle.InheritFrom(control), text));
        }
        else if (!string.IsNullOrEmpty(placeholder))
        {
            children.Add(new TextBox(null, ComputedStyle.InheritFrom(control) with { Color = PlaceholderColor }, placeholder));
        }

        var cols = FormControls.PositiveInt(element, AttributeNames.Cols, DefaultCols);
        var rows = FormControls.PositiveInt(element, AttributeNames.Rows, DefaultRows);
        return WithContentHeight(WithContentWidth(control, cols * CharWidth(control)), rows * LineHeight(control));
    }

    // One line of text that neither wraps nor collapses its spaces; an empty text keeps the line through a strut.
    private static TextBox SingleLine(ComputedStyle control, string text, Color? color)
    {
        var style = ComputedStyle.InheritFrom(control) with
        {
            WhiteSpaceCollapse = WhiteSpaceCollapse.Preserve,
            TextWrapMode = TextWrapMode.NoWrap,
            Color = color ?? control.Color,
        };
        return new TextBox(null, style, text.Length == 0 ? Strut : text);
    }

    private static BlockContainerBox OptionRow(ComputedStyle style, string text)
    {
        var row = new BlockContainerBox(null, style, childrenAreInline: true, establishesBfc: false);
        row.AppendChild(SingleLine(style, text, null));
        return row;
    }

    private static string ButtonLabel(Element element) =>
        element.GetAttribute(AttributeNames.Value) ?? FormControls.InputType(element) switch
        {
            "submit" => "Submit",
            "reset" => "Reset",
            _ => string.Empty,
        };

    // The options of a select in tree order: its option children and the options of its optgroup children; with the
    // groups themselves (before their options) for a list box.
    private static List<(Element Option, Element? Group)> OptionsOf(Element select, bool includeGroups = false)
    {
        var result = new List<(Element, Element?)>();
        for (var child = select.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.LocalName == HtmlNames.Option)
            {
                result.Add((child, null));
            }
            else if (child.LocalName == HtmlNames.Optgroup)
            {
                if (includeGroups)
                {
                    result.Add((child, null));
                }

                for (var option = child.FirstElementChild; option is not null; option = option.NextElementSibling)
                {
                    if (option.LocalName == HtmlNames.Option)
                    {
                        result.Add((option, child));
                    }
                }
            }
        }

        return result;
    }

    // The label attribute, else the text with its white space collapsed and trimmed (HTML: the option's label).
    private static string OptionText(Element option)
    {
        if (option.GetAttribute(AttributeNames.Label) is { Length: > 0 } label)
        {
            return label;
        }

        var text = option.TextContent ?? string.Empty;
        return string.Join(' ', text.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries));
    }

    private float TextWidth(string text, ComputedStyle style) =>
        text.Length == 0 ? 0 : _shaper.Shape(text, LayoutHelpers.ShapeOptionsOf(style)).Width;

    // The advance of "0", the CSS ch unit: the character width that size and cols count in.
    private float CharWidth(ComputedStyle style) => TextWidth("0", style);

    private float LineHeight(ComputedStyle style) => LayoutHelpers.LineHeightOf(style, LayoutHelpers.MetricsOf(style, _fonts));

    // An auto width becomes the given content width (plus padding and border under box-sizing: border-box).
    private static ComputedStyle WithContentWidth(ComputedStyle style, float contentWidth)
    {
        if (style.Width.Kind != LengthKind.Auto)
        {
            return style;
        }

        var extras = style.BoxSizing == BoxSizing.BorderBox
            ? FixedPadding(style.PaddingLeft) + FixedPadding(style.PaddingRight) + style.BorderLeftWidth + style.BorderRightWidth
            : 0;
        return style with { Width = new LengthPercentageAuto(contentWidth + extras, LengthKind.Length) };
    }

    private static ComputedStyle WithContentHeight(ComputedStyle style, float contentHeight)
    {
        if (style.Height.Kind != LengthKind.Auto)
        {
            return style;
        }

        var extras = style.BoxSizing == BoxSizing.BorderBox
            ? FixedPadding(style.PaddingTop) + FixedPadding(style.PaddingBottom) + style.BorderTopWidth + style.BorderBottomWidth
            : 0;
        return style with { Height = new LengthPercentageAuto(contentHeight + extras, LengthKind.Length) };
    }

    private static float FixedPadding(LengthPercentage padding) => padding.IsPercentage ? 0 : padding.Value;
}
