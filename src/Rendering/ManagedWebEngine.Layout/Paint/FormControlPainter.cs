using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// The marks of form control widgets (#1155) as ordinary display items: the check mark of a checked checkbox and the select
/// arrow as lines, the dot of a checked radio button as a rounded rectangle. Drawn only with appearance: auto. And the
/// selection and caret of a focused text control (#1179).
/// </summary>
internal static class FormControlPainter
{
    /// <summary>A focused text control while it is painted: see <see cref="FocusedFieldOf"/>.</summary>
    public sealed record FocusedField(Dom.FormControlState State, HashSet<TextFragment> Texts, TextFragment? CaretText, float CaretX,
        Rect? FallbackCaret, Color CaretColor)
    {
        public bool ShowCaret => State.CaretVisible && State.SelectionStart == State.SelectionEnd;
    }

    public static void PaintMarks(BoxFragment box, Rect borderBox, List<DisplayItem> items)
    {
        if (box.Node is not Dom.Element element)
        {
            return;
        }

        var kind = FormControls.KindOf(element);
        var content = new Rect(
            borderBox.X + box.Border.Left + box.Padding.Left,
            borderBox.Y + box.Border.Top + box.Padding.Top,
            Math.Max(0, borderBox.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right),
            Math.Max(0, borderBox.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom));
        if (kind == FormControlKind.Meter)
        {
            PaintMeter(element, content, FormControls.HasWidgetLook(box.Style), box.Style.Direction == Direction.Rtl, items);
            return;
        }

        if (!FormControls.HasWidgetLook(box.Style))
        {
            return;
        }

        var color = box.Style.Color;
        switch (kind)
        {
            case FormControlKind.Checkbox when Dom.FormControlState.IsChecked(element):
                var thickness = Math.Max(1.5f, content.Width / 7);
                var start = new Point(content.X + content.Width * 0.18f, content.Y + content.Height * 0.52f);
                var corner = new Point(content.X + content.Width * 0.42f, content.Y + content.Height * 0.76f);
                var end = new Point(content.X + content.Width * 0.82f, content.Y + content.Height * 0.26f);
                items.Add(new DrawLine(start, corner, thickness, color, LineStyle.Solid));
                items.Add(new DrawLine(corner, end, thickness, color, LineStyle.Solid));
                break;
            case FormControlKind.Radio when Dom.FormControlState.IsChecked(element):
                var inset = Math.Min(content.Width, content.Height) * 0.22f;
                var dot = new Rect(content.X + inset, content.Y + inset, content.Width - 2 * inset, content.Height - 2 * inset);
                var radius = new Size(dot.Width / 2, dot.Height / 2);
                items.Add(new FillRoundedRect(dot, new CornerRadii(radius, radius, radius, radius), color));
                break;
            case FormControlKind.DropDown:
                // A chevron centred in the one-em square at the end of the content box.
                var em = box.Style.FontSize;
                var centerX = content.X + content.Width - em / 2;
                var centerY = content.Y + content.Height / 2;
                var half = em * 0.25f;
                var left = new Point(centerX - half, centerY - half / 2);
                var tip = new Point(centerX, centerY + half / 2);
                var right = new Point(centerX + half, centerY - half / 2);
                items.Add(new DrawLine(left, tip, 1.5f, color, LineStyle.Solid));
                items.Add(new DrawLine(tip, right, 1.5f, color, LineStyle.Solid));
                break;
        }
    }

    // The meter's colours: Chrome's widget (appearance: auto) and the bars of its meter pseudo-elements (appearance: none).
    private static readonly Color MeterTrack = new(239, 239, 239, 255);
    private static readonly Color MeterBorder = new(118, 118, 118, 255);
    private static readonly Color[] MeterWidgetValue = [new(16, 124, 16, 255), new(255, 185, 0, 255), new(216, 59, 1, 255)];
    private static readonly Color MeterPlainBar = new(221, 221, 221, 255);
    private static readonly Color[] MeterPlainValue = [new(119, 170, 51, 255), new(221, 187, 51, 255), new(221, 68, 68, 255)];

    /// <summary>
    /// The bar of a meter (HTML 4.10.14, 15.5.13): the track over the content box and the value's part of it from the start,
    /// coloured by the gauge's region (optimum, suboptimal, even less good); the value fills from the inline start. With appearance: auto the rounded widget, with
    /// none the flat bars of the meter's pseudo-elements.
    /// </summary>
    private static void PaintMeter(Dom.Element element, Rect content, bool widget, bool rtl, List<DisplayItem> items)
    {
        if (content.Width <= 0 || content.Height <= 0)
        {
            return;
        }

        var (fraction, region) = MeterGauge(element);
        // The value fills from the start: from the right in a right-to-left meter.
        var fill = new Rect(rtl ? content.X + content.Width * (1 - fraction) : content.X, content.Y, content.Width * fraction, content.Height);
        if (!widget)
        {
            items.Add(new FillRect(content, MeterPlainBar));
            if (fill.Width > 0)
            {
                items.Add(new FillRect(fill, MeterPlainValue[region]));
            }

            return;
        }

        var r = Math.Min(content.Height / 2, 4f);
        var radius = new Size(r, r);
        var radii = new CornerRadii(radius, radius, radius, radius);
        items.Add(new FillRoundedRect(content, radii, MeterBorder));
        var inner = new Rect(content.X + 1, content.Y + 1, Math.Max(0, content.Width - 2), Math.Max(0, content.Height - 2));
        var innerRadius = new Size(Math.Max(0, r - 1), Math.Max(0, r - 1));
        var innerRadii = new CornerRadii(innerRadius, innerRadius, innerRadius, innerRadius);
        items.Add(new FillRoundedRect(inner, innerRadii, MeterTrack));
        if (inner.Width * fraction > 0)
        {
            var filled = inner.Width * fraction;
            items.Add(new FillRoundedRect(new Rect(rtl ? inner.X + inner.Width - filled : inner.X, inner.Y, filled, inner.Height), innerRadii,
                MeterWidgetValue[region]));
        }
    }

    /// <summary>
    /// The meter's value as a fraction of its range and its region (0 optimum, 1 suboptimal, 2 even less good), by the
    /// boundary and region rules of HTML 4.10.14.
    /// </summary>
    internal static (float Fraction, int Region) MeterGauge(Dom.Element element)
    {
        var min = MeterNumber(element, Dom.AttributeNames.Min) ?? 0;
        var max = MeterNumber(element, Dom.AttributeNames.Max) ?? 1;
        max = Math.Max(max, min);
        var value = Math.Clamp(MeterNumber(element, Dom.AttributeNames.Value) ?? 0, min, max);
        var low = Math.Clamp(MeterNumber(element, Dom.AttributeNames.Low) ?? min, min, max);
        var high = Math.Clamp(MeterNumber(element, Dom.AttributeNames.High) ?? max, low, max);
        var optimum = Math.Clamp(MeterNumber(element, Dom.AttributeNames.Optimum) ?? (min + max) / 2, min, max);
        int region;
        if (optimum < low)
        {
            region = value <= low ? 0 : value <= high ? 1 : 2;
        }
        else if (optimum > high)
        {
            region = value >= high ? 0 : value >= low ? 1 : 2;
        }
        else
        {
            region = value >= low && value <= high ? 0 : 1;
        }

        return (max > min ? (float)((value - min) / (max - min)) : 0, region);
    }

    // A floating-point attribute by the rules for parsing floating-point number values, which allow no leading plus sign.
    private static double? MeterNumber(Dom.Element element, string attribute) =>
        element.GetAttribute(attribute)?.TrimStart() is { } text && !text.StartsWith('+') && Dom.FormValidation.TryNumber(text, out var number)
            ? number
            : null;

    /// <summary>
    /// The state of a focused text field or textarea as paint needs it (#1179): its text fragments (generated text whose
    /// source offsets index its value), the fragment and x of the caret, and a fallback caret for when no fragment holds the
    /// caret (an empty textarea, the line after a trailing line feed). Null for any other box.
    /// </summary>
    public static FocusedField? FocusedFieldOf(BoxFragment box, Rect borderBox)
    {
        if (box.Node is not Dom.Element element || element.FormState is not { } state
            || !element.State.HasFlag(Dom.ElementState.Focus)
            || FormControls.KindOf(element) is not (FormControlKind.TextField or FormControlKind.TextArea))
        {
            return null;
        }

        var texts = new List<(TextFragment Text, Point Position)>();
        CollectTexts(box, borderBox.X - box.Offset.X, borderBox.Y - box.Offset.Y, texts);
        var caret = state.Caret;
        TextFragment? caretText = null;
        var caretX = 0f;
        Rect? fallback = null;
        foreach (var (text, _) in texts)
        {
            if (!TryGetSpan(text, out var first, out var last))
            {
                continue;
            }

            var start = text.SourceOffsets[first];
            var end = text.SourceOffsets[last];
            // A caret on a soft wrap belongs to the start of the next line.
            if (caret >= start && caret <= end && (caretText is null || caret < end))
            {
                caretText = text;
                var index = first;
                while (index < last && text.SourceOffsets[index] < caret)
                {
                    index++;
                }

                caretX = SelectionGeometry.BoundaryX(text, index);
                if (caret < end)
                {
                    break;
                }
            }
        }

        if (caretText is null)
        {
            // No fragment holds the caret (it follows a line feed with no text after it, or the field is empty): it starts the
            // line below the last text before it, one line further per line feed in between.
            var below = new Point(borderBox.X + box.Border.Left + box.Padding.Left, borderBox.Y + box.Border.Top + box.Padding.Top);
            var height = box.Style.FontSize * 1.2f;
            var from = 0;
            foreach (var (text, position) in texts)
            {
                if (TryGetSpan(text, out _, out var last) && text.SourceOffsets[last] <= caret)
                {
                    below = new Point(below.X, position.Y);
                    height = text.Size.Height;
                    from = text.SourceOffsets[last];
                }
            }

            var value = state.Value;
            var lineFeeds = value.AsSpan(Math.Min(from, value.Length), Math.Clamp(caret - from, 0, value.Length - Math.Min(from, value.Length)))
                .Count('\n');
            fallback = new Rect(below.X, below.Y + lineFeeds * height, BoxTreeBuilder.CaretWidth, height);
        }

        return new FocusedField(state, [.. texts.Select(t => t.Text)], caretText, caretX, fallback, box.Style.Color);
    }

    /// <summary>The rendered characters of a field's text fragment inside the field's selection, as indices into its text.</summary>
    public static bool TryGetSelectedCharacters(TextFragment text, Dom.FormControlState state, out int from, out int to)
    {
        from = to = 0;
        if (state.SelectionStart == state.SelectionEnd || !TryGetSpan(text, out var first, out var last))
        {
            return false;
        }

        from = first;
        while (from < last && text.SourceOffsets[from] < state.SelectionStart)
        {
            from++;
        }

        to = from;
        while (to < last && text.SourceOffsets[to] < state.SelectionEnd)
        {
            to++;
        }

        return from < to;
    }

    /// <summary>The rendered characters of a field's text fragment inside its IME composition (#1384), as indices into its text.</summary>
    public static bool TryGetCompositionCharacters(TextFragment text, Dom.FormControlState state, out int from, out int to)
    {
        from = to = 0;
        if (!state.IsComposing || state.CompositionStart == state.CompositionEnd || !TryGetSpan(text, out var first, out var last))
        {
            return false;
        }

        from = first;
        while (from < last && text.SourceOffsets[from] < state.CompositionStart)
        {
            from++;
        }

        to = from;
        while (to < last && text.SourceOffsets[to] < state.CompositionEnd)
        {
            to++;
        }

        return from < to;
    }

    // The rendered characters of the fragment, if its characters map to the source text.
    private static bool TryGetSpan(TextFragment text, out int first, out int last)
    {
        first = last = 0;
        if (text.Text.Length == 0 || text.SourceOffsets.Count != text.Text.Length + 1)
        {
            return false;
        }

        first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
        last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
        return true;
    }

    private static void CollectTexts(Fragment fragment, float x, float y, List<(TextFragment, Point)> result)
    {
        x += fragment.Offset.X;
        y += fragment.Offset.Y;
        if (fragment is TextFragment text)
        {
            result.Add((text, new Point(x, y)));
            return;
        }

        var children = fragment switch
        {
            BoxFragment box => box.Children,
            // A focused field shows the whole line of a line cut by text-overflow: ellipsis (#1607).
            LineFragment line => (line.Unellipsized ?? line).Children,
            _ => [],
        };
        foreach (var child in children)
        {
            CollectTexts(child, x, y, result);
        }
    }

    /// <summary>The fragment of a fieldset's rendered legend (laid out in the gap of its top border), null for any other box.</summary>
    public static BoxFragment? RenderedLegend(BoxFragment box) =>
        box.Node is Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Fieldset }
            ? box.Children.OfType<BoxFragment>().FirstOrDefault(c => c.Node is Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Legend })
            : null;
}
