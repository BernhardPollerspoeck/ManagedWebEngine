using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout.Inline;

internal enum InlineItemKind : byte { Text, Open, Close, Atomic, ForcedBreak, Marker, Float, OutOfFlow }

/// <summary>
/// One item of a block container's inline content in order: a text run (white space collapsed, transformed and shaped),
/// the start or end of an inline box, an atomic inline, a forced break, an outside list marker, a float or an absolutely
/// positioned box (which only keeps its static position).
/// </summary>
internal sealed class InlineItem(InlineItemKind kind, Box box)
{
    public InlineItemKind Kind { get; } = kind;

    public Box Box { get; } = box;

    /// <summary>Text: the text after collapsing and text-transform.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Text: the offset in the text box's text of every character of <see cref="Text"/>, and the end as last entry.</summary>
    public int[] SourceOffsets { get; init; } = [];

    /// <summary>Text: the offset of <see cref="Text"/> in the paragraph string.</summary>
    public int ParagraphStart { get; set; }

    /// <summary>Text: the advance of every UTF-16 unit (a cluster's advance on its first unit).</summary>
    public float[] Advances { get; set; } = [];

    /// <summary>Text: the shaped runs, per bidi level run in logical order; the runs of a right-to-left level run in visual order.</summary>
    public ShapedText? Shaped { get; set; }

    /// <summary>Text: the bidi embedding level of every UTF-16 unit; atomic: one entry. Empty without a bidi resolver.</summary>
    public byte[] Levels { get; set; } = [];
}

/// <summary>Collects the inline items of a block container: white space processing per white-space, text-transform.</summary>
internal static class InlineItemCollector
{
    public static List<InlineItem> Collect(Box container)
    {
        var items = new List<InlineItem>();
        var afterSpace = true; // collapsible white space at the start of the block is removed
        foreach (var child in container.Children)
        {
            Add(child, items, ref afterSpace);
        }

        return items;
    }

    private static void Add(Box box, List<InlineItem> items, ref bool afterSpace)
    {
        if (BoxTreeBuilder.IsOutOfFlow(box.Style) && box is not (TextBox or InlineBox or LineBreakBox))
        {
            items.Add(new InlineItem(InlineItemKind.OutOfFlow, box));
            return;
        }

        switch (box)
        {
            case TextBox text:
                AddText(text, items, ref afterSpace);
                break;
            case LineBreakBox:
                items.Add(new InlineItem(InlineItemKind.ForcedBreak, box));
                afterSpace = true;
                break;
            case InlineBox:
                items.Add(new InlineItem(InlineItemKind.Open, box));
                foreach (var child in box.Children)
                {
                    Add(child, items, ref afterSpace);
                }

                items.Add(new InlineItem(InlineItemKind.Close, box));
                break;
            case ListMarkerBox:
                items.Add(new InlineItem(InlineItemKind.Marker, box));
                break;
            case var _ when BoxTreeBuilder.IsFloat(box):
                items.Add(new InlineItem(InlineItemKind.Float, box));
                break;
            default:
                items.Add(new InlineItem(InlineItemKind.Atomic, box));
                afterSpace = false;
                break;
        }
    }

    // CSS Text 3 §4.1: collapse keeps one space per run of spaces, tabs and line feeds; preserve-breaks keeps line feeds
    // as forced breaks; preserve and break-spaces keep everything (line feeds become forced breaks).
    private static void AddText(TextBox box, List<InlineItem> items, ref bool afterSpace)
    {
        var mode = box.Style.WhiteSpaceCollapse;
        var builder = new StringBuilder(box.Text.Length);
        var sources = new List<int>(box.Text.Length + 1);
        for (var index = 0; index < box.Text.Length; index++)
        {
            var raw = box.Text[index];
            var c = raw == '\r' || raw == '\f' ? '\n' : raw;
            if (c == '\n' && mode != WhiteSpaceCollapse.Collapse)
            {
                if (mode == WhiteSpaceCollapse.PreserveBreaks)
                {
                    // Spaces before a preserved line feed are removed.
                    while (builder.Length > 0 && builder[^1] == ' ')
                    {
                        builder.Length--;
                        sources.RemoveAt(sources.Count - 1);
                    }
                }

                Flush(box, builder, sources, index, items);
                items.Add(new InlineItem(InlineItemKind.ForcedBreak, box));
                afterSpace = true;
                continue;
            }

            if (mode is WhiteSpaceCollapse.Collapse or WhiteSpaceCollapse.PreserveBreaks && c is ' ' or '\t' or '\n')
            {
                if (!afterSpace)
                {
                    builder.Append(' ');
                    sources.Add(index);
                }

                afterSpace = true;
                continue;
            }

            builder.Append(c);
            sources.Add(index);
            afterSpace = mode is WhiteSpaceCollapse.Collapse or WhiteSpaceCollapse.PreserveBreaks ? false : c == ' ';
        }

        Flush(box, builder, sources, box.Text.Length, items);
    }

    private static void Flush(TextBox box, StringBuilder builder, List<int> sources, int end, List<InlineItem> items)
    {
        if (builder.Length == 0)
        {
            return;
        }

        var text = Transform(builder.ToString(), box.Style.TextTransform);
        sources.Add(end);
        // A transform that changes the length (none of the invariant ones do) leaves the offsets unknown.
        items.Add(new InlineItem(InlineItemKind.Text, box)
        {
            Text = text,
            SourceOffsets = text.Length == builder.Length ? [.. sources] : [],
        });
        builder.Clear();
        sources.Clear();
    }

    private static string Transform(string text, TextTransform transform)
    {
        switch (transform)
        {
            case TextTransform.Uppercase:
                return text.ToUpperInvariant();
            case TextTransform.Lowercase:
                return text.ToLowerInvariant();
            case TextTransform.Capitalize:
                var chars = text.ToCharArray();
                for (var i = 0; i < chars.Length; i++)
                {
                    if (char.IsLetter(chars[i]) && (i == 0 || char.IsWhiteSpace(chars[i - 1])))
                    {
                        chars[i] = char.ToUpper(chars[i], CultureInfo.InvariantCulture);
                    }
                }

                return new string(chars);
            default:
                return text;
        }
    }
}
