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

    // The colour of ::placeholder (#1234); the default of the user-agent sheet when the style engine computed none.
    private static Color PlaceholderColorOf(Element element) => ElementStyle.Of(element)?.Placeholder?.Color ?? PlaceholderColor;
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
            case FormControlKind.File:
                children.Add(FileButton(control, element.HasAttribute(AttributeNames.Multiple) ? "Choose files" : "Choose file"));
                children.Add(SingleLine(control, " " + FileLabel(element), null));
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
            case FormControlKind.Meter:
                // The meter's bar has no content: the paint phase draws it in the control's content box.
                break;
        }

        if (element.FormState?.ValidationMessage is { Length: > 0 } message)
        {
            children.Add(ValidationBubble(control, message));
            if (control.Position == Position.Static)
            {
                control = control with { Position = Position.Relative };
            }
        }

        output.Add(CreateBlockContainer(element, control, children, establishesBfc: true, background));
        return true;
    }

    private static readonly Color BubbleBackground = new(255, 255, 225, 255);
    private static readonly Color BubbleText = new(0, 0, 0, 255);

    /// <summary>
    /// The simple message bubble of a failed constraint validation (#1180): a box with the message right below the control,
    /// above everything else of the page, like the open drop-down list.
    /// </summary>
    private static BlockContainerBox ValidationBubble(ComputedStyle control, string message)
    {
        var style = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false)) with
        {
            Position = Position.Absolute,
            ZIndex = int.MaxValue,
            Left = new LengthPercentageAuto(0, LengthKind.Length),
            Top = new LengthPercentageAuto(100, LengthKind.Percentage),
            MarginTop = new LengthPercentageAuto(4, LengthKind.Length),
            FontSize = 13,
            Color = BubbleText,
            BackgroundColor = BubbleBackground,
            PaddingTop = new LengthPercentage(4, false), PaddingBottom = new LengthPercentage(4, false),
            PaddingLeft = new LengthPercentage(6, false), PaddingRight = new LengthPercentage(6, false),
            BorderTopWidth = 1, BorderRightWidth = 1, BorderBottomWidth = 1, BorderLeftWidth = 1,
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid, BorderBottomStyle = BorderStyle.Solid,
            BorderLeftStyle = BorderStyle.Solid, BorderTopColor = DropDownBorderColor, BorderRightColor = DropDownBorderColor,
            BorderBottomColor = DropDownBorderColor, BorderLeftColor = DropDownBorderColor,
        };
        var bubble = new BlockContainerBox(null, style, childrenAreInline: true, establishesBfc: true);
        bubble.AppendChild(SingleLine(style, message, null));
        return bubble;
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
            ? SingleLine(control, placeholder, PlaceholderColorOf(element))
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
        if (state.ValidationMessage is { Length: > 0 })
        {
            // The validation bubble below the field must not be clipped by it: an inner box clips the value instead.
            children.Add(ClipBox(control, [shifted], null));
            return control;
        }

        children.Add(shifted);
        return control with { OverflowX = Overflow.Clip, OverflowY = Overflow.Clip };
    }

    /// <summary>
    /// An anonymous block that clips <paramref name="content"/> (to <paramref name="height"/> when given): used instead of
    /// clipping the control itself while its validation bubble shows, since the bubble is a child of the control (#1180).
    /// </summary>
    private static BlockContainerBox ClipBox(ComputedStyle control, IEnumerable<Box> content, float? height)
    {
        var style = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false)) with
        {
            OverflowX = Overflow.Clip,
            OverflowY = Overflow.Clip,
            Height = height is { } fixedHeight ? new LengthPercentageAuto(fixedHeight, LengthKind.Length) : default,
        };
        var box = new BlockContainerBox(null, style, childrenAreInline: false, establishesBfc: true);
        foreach (var child in content)
        {
            box.AppendChild(child);
        }

        return box;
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
        // The selectedness of the options' state (#1180), else their selected attribute.
        var selected = options.LastOrDefault(o => FormControlState.IsSelected(o.Option)).Option
            ?? options.FirstOrDefault(o => !o.Option.HasAttribute(AttributeNames.Disabled)).Option;
        children.Add(SingleLine(control, selected is null ? string.Empty : OptionText(selected), null));
        var widest = options.Count == 0 ? 0 : options.Max(o => TextWidth(OptionText(o.Option), control));
        // The arrow sits in a square of one em at the end of the content box; without the widget look there is none.
        var arrow = FormControls.HasWidgetLook(control) ? control.FontSize : 0;
        if (element.FormState is { Open: true } state && options.Count > 0)
        {
            children.Add(DropDownList(control, options, state.ActiveOption));
            if (control.Position == Position.Static)
            {
                // The list is placed against the control.
                control = control with { Position = Position.Relative };
            }
        }

        return WithContentWidth(control, widest + arrow);
    }

    private static readonly Color DropDownBorderColor = new(118, 118, 118, 255);
    private static readonly Color ActiveOptionColor = new(30, 144, 255, 255);
    private static readonly Color ActiveOptionTextColor = new(255, 255, 255, 255);
    private static readonly Color DropDownBackground = new(255, 255, 255, 255);

    /// <summary>
    /// The open drop-down list of a select (#1180), drawn by the engine as an overlay over the page: an absolutely positioned box
    /// right below the control, at least as wide as it, above everything else of the page (the largest z-index), one row per
    /// option with the active one highlighted. The rows' node is their option, so a click hits it.
    /// </summary>
    private static BlockContainerBox DropDownList(ComputedStyle control, List<(Element Option, Element? Group)> options, int active)
    {
        var style = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false)) with
        {
            Position = Position.Absolute,
            ZIndex = int.MaxValue,
            Left = new LengthPercentageAuto(-control.BorderLeftWidth, LengthKind.Length),
            Top = new LengthPercentageAuto(100, LengthKind.Percentage),
            MinWidth = new LengthPercentageAuto(100, LengthKind.Percentage),
            BackgroundColor = DropDownBackground,
            BorderTopWidth = 1, BorderRightWidth = 1, BorderBottomWidth = 1, BorderLeftWidth = 1,
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid, BorderBottomStyle = BorderStyle.Solid,
            BorderLeftStyle = BorderStyle.Solid, BorderTopColor = DropDownBorderColor, BorderRightColor = DropDownBorderColor,
            BorderBottomColor = DropDownBorderColor, BorderLeftColor = DropDownBorderColor,
        };
        var list = new BlockContainerBox(null, style, childrenAreInline: false, establishesBfc: true);
        for (var i = 0; i < options.Count; i++)
        {
            var (option, group) = options[i];
            var isActive = i == active;
            var rowStyle = ComputedStyle.CreateAnonymous(style, new Display(DisplayOutside.Block, DisplayInside.Flow, false)) with
            {
                PaddingLeft = new LengthPercentage(4 + (group is null ? 0 : control.FontSize), false),
                PaddingRight = new LengthPercentage(4, false),
                BackgroundColor = isActive ? ActiveOptionColor : default,
                Color = option.HasAttribute(AttributeNames.Disabled) ? DisabledOptionColor : isActive ? ActiveOptionTextColor : control.Color,
            };
            list.AppendChild(OptionRow(rowStyle, OptionText(option), option));
        }

        return list;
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
                BackgroundColor = FormControlState.IsSelected(option) ? SelectedOptionColor : default,
                Color = option.HasAttribute(AttributeNames.Disabled) ? DisabledOptionColor : control.Color,
            };
            children.Add(OptionRow(rowStyle, text, option));
            widest = Math.Max(widest, TextWidth(text, rowStyle) + 4 + indent);
        }

        var rows = FormControls.PositiveInt(element, AttributeNames.Size, element.HasAttribute(AttributeNames.Multiple) ? DefaultListBoxSize : 1);
        // More options than rows are cut off: the list box is no scroll container (#1181) yet.
        if (element.FormState?.ValidationMessage is { Length: > 0 })
        {
            // The validation bubble below the list box must not be clipped by it: an inner box clips the rows instead.
            var rowsBox = ClipBox(control, [.. children], rows * lineHeight);
            children.Clear();
            children.Add(rowsBox);
            return WithContentHeight(WithContentWidth(control, widest), rows * lineHeight);
        }

        var clipped = control with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden };
        return WithContentHeight(WithContentWidth(clipped, widest), rows * lineHeight);
    }

    private ComputedStyle BuildTextArea(Element element, ComputedStyle control, List<Box> children)
    {
        var text = element.FormState?.Value ?? element.TextContent ?? string.Empty;
        // The placeholder's line breaks (CR LF, CR or LF) are line breaks (HTML 4.10.11).
        var placeholder = element.GetAttribute(AttributeNames.Placeholder)?.Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length > 0)
        {
            children.Add(new TextBox(null, ComputedStyle.InheritFrom(control), text));
        }
        else if (!string.IsNullOrEmpty(placeholder))
        {
            children.Add(new TextBox(null, ComputedStyle.InheritFrom(control) with { Color = PlaceholderColorOf(element) }, placeholder));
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

    // A row of a list box or drop-down list; its node is the option (null for a group label), so a click hits the option.
    private static BlockContainerBox OptionRow(ComputedStyle style, string text, Element? option = null)
    {
        var row = new BlockContainerBox(option, style, childrenAreInline: true, establishesBfc: false);
        row.AppendChild(SingleLine(style, text, null));
        return row;
    }

    private static readonly Color FileButtonBackground = new(239, 239, 239, 255);

    // The button of a file input (#1273), drawn like a button of the user agent style sheet; the input's own box has no
    // border and no background, as in Chrome.
    private static BlockContainerBox FileButton(ComputedStyle control, string text)
    {
        var style = ComputedStyle.CreateAnonymous(control, new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false)) with
        {
            BackgroundColor = FileButtonBackground,
            PaddingTop = new LengthPercentage(1, false), PaddingBottom = new LengthPercentage(1, false),
            PaddingLeft = new LengthPercentage(6, false), PaddingRight = new LengthPercentage(6, false),
            BorderTopWidth = 1, BorderRightWidth = 1, BorderBottomWidth = 1, BorderLeftWidth = 1,
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid, BorderBottomStyle = BorderStyle.Solid,
            BorderLeftStyle = BorderStyle.Solid, BorderTopColor = DropDownBorderColor, BorderRightColor = DropDownBorderColor,
            BorderBottomColor = DropDownBorderColor, BorderLeftColor = DropDownBorderColor,
        };
        var button = new BlockContainerBox(null, style, childrenAreInline: true, establishesBfc: true);
        button.AppendChild(SingleLine(style, text, null));
        return button;
    }

    // What a file input shows next to its button, as Chrome: "No file chosen" ("No files chosen" for multiple), the chosen
    // file's name, or "N files".
    private static string FileLabel(Element element) => element.FormState?.Files switch
    {
        null or { Count: 0 } => element.HasAttribute(AttributeNames.Multiple) ? "No files chosen" : "No file chosen",
        { Count: 1 } files => files[0].Name,
        var files => files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " files",
    };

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
