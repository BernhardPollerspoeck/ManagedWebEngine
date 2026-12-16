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
        if (box.Node is not Dom.Element element || !FormControls.HasWidgetLook(box.Style))
        {
            return;
        }

        var kind = FormControls.KindOf(element);
        var content = new Rect(
            borderBox.X + box.Border.Left + box.Padding.Left,
            borderBox.Y + box.Border.Top + box.Padding.Top,
            Math.Max(0, borderBox.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right),
            Math.Max(0, borderBox.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom));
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
            LineFragment line => line.Children,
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
