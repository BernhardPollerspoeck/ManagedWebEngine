using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

using ManagedWebEngine.Layout.Positioned;

namespace ManagedWebEngine.Layout.Inline;

/// <summary>
/// Inline flow (CSS 2.2 §9.4.2, §10.8; CSS Text 3): lays out the inline content of a block container into line boxes:
/// white space collapsing, text-transform, shaping through the Text contract, line breaking at the line breaker's
/// opportunities, text-align (incl. justify), line-height, vertical-align, inline padding/borders/margins and atomic
/// inlines (inline-blocks and inline replaced elements, laid out through <see cref="ILayoutContext.LayoutChild"/>).
/// </summary>
public sealed class InlineFormattingContext : IFormattingContext
{
    private const float Epsilon = 0.01f;

    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var ctx = context;
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, ctx, () => ComputeIntrinsicSizes(box, ctx));
        edges = LayoutHelpers.WithScrollbarGutter(box, edges, context);
        var contentLeft = edges.Border.Left + edges.Padding.Left;
        var contentTop = edges.Border.Top + edges.Padding.Top;
        var contentWidth = Math.Max(0, borderWidth - contentLeft - edges.Border.Right - edges.Padding.Right);
        var definiteHeight = LayoutHelpers.DefiniteContentBlockSize(box, edges, space);

        var items = InlineItemCollector.Collect(box);
        var paragraph = Prepare(box, items, context);
        var atomics = new Dictionary<InlineItem, (LayoutResult Result, Edges Margin)>();
        foreach (var item in items)
        {
            if (item.Kind == InlineItemKind.Atomic)
            {
                var childEdges = BoxModel.ResolveEdges(item.Box.Style, contentWidth);
                var available = Math.Max(0, contentWidth - childEdges.Margin.Left - childEdges.Margin.Right);
                var result = context.LayoutChild(item.Box, new ConstraintSpace(available, null, contentWidth, definiteHeight));
                atomics[item] = (result, childEdges.Margin);
            }
        }

        // A box that establishes a block formatting context starts without floats and contains its own (CSS 2.2 §10.6.7).
        var establishesBfc = box is not BlockContainerBox { EstablishesBfc: false };
        var incoming = establishesBfc ? ExclusionSpace.Empty : space.Exclusions ?? ExclusionSpace.Empty;
        var flow = new LineFlow(box, context, contentLeft, contentTop, contentWidth, definiteHeight, atomics,
            incoming.Translate(-contentLeft, -contentTop));
        var lines = BreakLines(items, paragraph, contentWidth, contentWidth,
            item => atomics[item].Result.Fragment.Size.Width + atomics[item].Margin.Left + atomics[item].Margin.Right, flow);
        flow.PlaceQueued();

        var children = flow.Fragments;
        var y = flow.Y;
        var firstBaseline = flow.FirstBaseline;
        var lastBaseline = flow.LastBaseline;
        if (style.TextOverflow == TextOverflow.Ellipsis && LayoutHelpers.ClipsOverflow(style))
        {
            for (var i = 0; i < children.Count; i++)
            {
                if (children[i] is LineFragment line)
                {
                    children[i] = Ellipsize(line, style, line.Size.Width, context);
                }
            }
        }

        AddDroppedOutOfFlow(items, lines, [.. flow.LineTops], y, new Point(contentLeft, contentTop), children);
        if (establishesBfc && flow.Exclusions.Bottom is { } floatBottom)
        {
            y = Math.Max(y, floatBottom);
        }

        if (items.FirstOrDefault(item => item.Kind == InlineItemKind.Marker) is { } markerItem)
        {
            var marker = context.LayoutChild(markerItem.Box, new ConstraintSpace(contentWidth, null, contentWidth, definiteHeight));
            var markerBaseline = marker.FirstBaseline ?? 0;
            var markerY = (firstBaseline ?? contentTop + markerBaseline) - markerBaseline;
            children.Insert(0, LayoutHelpers.MoveTo(marker.Fragment, new Point(contentLeft - marker.Fragment.Size.Width, markerY)));
        }

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, y, borderWidth);
        var clips = LayoutHelpers.ClipsOverflow(style);
        var boxFragment = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding,
            children, clips, box.Background);
        return new LayoutResult(boxFragment)
        {
            FirstBaseline = clips ? null : firstBaseline,
            LastBaseline = clips ? null : lastBaseline,
            Exclusions = establishesBfc || flow.Exclusions.IsEmpty ? null : flow.Exclusions.Translate(contentLeft, contentTop),
        };
    }

    // Absolutely positioned boxes on lines that were dropped as empty (CSS 2.2 §9.4.2) keep their static position at the
    // start of the next line, or below the last line.
    private static void AddDroppedOutOfFlow(List<InlineItem> items, List<LineData> lines, float[] lineTops, float bottom, Point content,
        List<Fragment> children)
    {
        var placed = lines.SelectMany(l => l.Pieces).Where(p => p.Item.Kind == InlineItemKind.OutOfFlow).Select(p => p.Item).ToHashSet();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.Kind != InlineItemKind.OutOfFlow || placed.Contains(item))
            {
                continue;
            }

            var top = bottom;
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Pieces.Count > 0 && items.IndexOf(lines[i].Pieces[0].Item) > index)
                {
                    top = lineTops[i];
                    break;
                }
            }

            children.Add(PositionedLayout.Placeholder(item.Box, new Point(content.X, content.Y + top)));
        }
    }

    public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        var (min, max) = ContentSizes(box, context);
        return LayoutHelpers.ApplyOwnWidth(box.Style, min, max);
    }

    public IntrinsicSizes ComputeContentIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        var (min, max) = ContentSizes(box, context);
        return LayoutHelpers.ApplyExtras(box.Style, min, max);
    }

    // The widths of the longest line when breaking at every opportunity (min-content) and only at forced breaks (max-content).
    private static (float Min, float Max) ContentSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var items = InlineItemCollector.Collect(box);
        var paragraph = Prepare(box, items, context);
        var sizes = new Dictionary<InlineItem, (IntrinsicSizes Sizes, float Margins)>();
        foreach (var item in items)
        {
            if (item.Kind == InlineItemKind.Atomic)
            {
                var margins = LayoutHelpers.FixedMargin(item.Box.Style.MarginLeft) + LayoutHelpers.FixedMargin(item.Box.Style.MarginRight);
                sizes[item] = (context.GetIntrinsicSizes(item.Box), margins);
            }
        }

        var min = BreakLines(items, paragraph, 0, 0, item => sizes[item].Sizes.MinContent + sizes[item].Margins)
            .Select(line => line.Width).DefaultIfEmpty(0).Max();
        var max = BreakLines(items, paragraph, float.PositiveInfinity, 0, item => sizes[item].Sizes.MaxContent + sizes[item].Margins)
            .Select(line => line.Width).DefaultIfEmpty(0).Max();

        // Floats: the widest one sets a lower bound; at max-content the floats of a row sit beside the longest line
        // (a float with clear starts a new row).
        var row = 0f;
        var widestRow = 0f;
        foreach (var item in items.Where(item => item.Kind == InlineItemKind.Float))
        {
            var floatSizes = context.GetIntrinsicSizes(item.Box);
            var margins = LayoutHelpers.FixedMargin(item.Box.Style.MarginLeft) + LayoutHelpers.FixedMargin(item.Box.Style.MarginRight);
            min = Math.Max(min, floatSizes.MinContent + margins);
            if (item.Box.Style.Clear != Clear.None)
            {
                row = 0;
            }

            row += floatSizes.MaxContent + margins;
            widestRow = Math.Max(widestRow, row);
        }

        return (min, max + widestRow);
    }

    /// <summary>
    /// Resolves the bidi levels of the paragraph, shapes the text items per level run and finds the break opportunities of
    /// the whole paragraph.
    /// </summary>
    private static Paragraph Prepare(Box container, List<InlineItem> items, ILayoutContext context)
    {
        if (context.BidiResolver is { } resolver)
        {
            ResolveLevels(container, items, resolver);
        }

        var text = new System.Text.StringBuilder();
        var wrap = new List<bool>();
        foreach (var item in items)
        {
            if (item.Kind == InlineItemKind.Text)
            {
                item.ParagraphStart = text.Length;
                text.Append(item.Text);
                var allowed = item.Box.Style.TextWrapMode == TextWrapMode.Wrap;
                for (var i = 0; i < item.Text.Length; i++)
                {
                    wrap.Add(allowed);
                }

                var shaped = Shape(item, context);
                var advances = new float[item.Text.Length];
                foreach (var run in shaped.Runs)
                {
                    for (var g = 0; g < run.GlyphIds.Length; g++)
                    {
                        var cluster = run.Clusters[g];
                        if (cluster >= 0 && cluster < advances.Length)
                        {
                            advances[cluster] += run.Advances[g];
                        }
                    }
                }

                item.Shaped = shaped;
                item.Advances = advances;
            }
            else if (item.Kind == InlineItemKind.Atomic)
            {
                item.ParagraphStart = text.Length;
                text.Append('￼');
                wrap.Add(true);
            }
        }

        var breaks = new LineBreakKind[text.Length];
        context.LineBreaker.FindBreakOpportunities(text.ToString(), null, breaks);
        return new Paragraph(breaks, wrap.ToArray());
    }

    // CSS Writing Modes 3 §2.4: the paragraph's text with the bidi controls of the inline boxes' unicode-bidi around their
    // content; the container's direction is the paragraph direction (plaintext: from the first strong character).
    private static void ResolveLevels(Box container, List<InlineItem> items, IBidiResolver resolver)
    {
        var text = new System.Text.StringBuilder();
        var positions = new List<int>();
        // The inline boxes open at this point, so a forced line break can close and reopen their bidi contexts.
        var open = new List<ComputedStyle>();
        foreach (var item in items)
        {
            var style = item.Box.Style;
            switch (item.Kind)
            {
                case InlineItemKind.Text:
                    positions.Add(text.Length);
                    text.Append(item.Text);
                    break;
                case InlineItemKind.Atomic:
                    positions.Add(text.Length);
                    text.Append('\uFFFC');
                    break;
                case InlineItemKind.ForcedBreak:
                    // A forced line break (a preserved line feed, br) ends a bidi paragraph; the embeddings and isolates open
                    // around it close before it and open again after it (CSS Writing Modes 3, 2.4.2), as in Chrome.
                    for (var i = open.Count - 1; i >= 0; i--)
                    {
                        text.Append(BidiCloser(open[i]));
                    }

                    text.Append('\u2029');
                    foreach (var outer in open)
                    {
                        text.Append(BidiOpener(outer));
                    }

                    break;
                case InlineItemKind.Open:
                    open.Add(style);
                    text.Append(BidiOpener(style));
                    break;
                case InlineItemKind.Close:
                    if (open.Count > 0)
                    {
                        open.RemoveAt(open.Count - 1);
                    }

                    text.Append(BidiCloser(style));
                    break;
            }
        }

        var levels = new byte[text.Length];
        TextDirection? direction = container.Style.UnicodeBidi == UnicodeBidi.Plaintext ? null
            : container.Style.Direction == Direction.Rtl ? TextDirection.Rtl : TextDirection.Ltr;
        resolver.ResolveLevels(text.ToString(), direction, levels);
        var next = 0;
        foreach (var item in items)
        {
            if (item.Kind is InlineItemKind.Text or InlineItemKind.Atomic)
            {
                var start = positions[next++];
                item.Levels = levels[start..(start + Math.Max(1, item.Text.Length))];
            }
        }
    }

    // The bidi control characters that open an inline box's embedding, isolate or override (CSS Writing Modes 3, 2.4.2).
    private static string BidiOpener(ComputedStyle style)
    {
        var rtl = style.Direction == Direction.Rtl;
        return style.UnicodeBidi switch
        {
            UnicodeBidi.Embed => rtl ? "\u202B" : "\u202A",
            UnicodeBidi.Isolate => rtl ? "\u2067" : "\u2066",
            UnicodeBidi.BidiOverride => rtl ? "\u202E" : "\u202D",
            UnicodeBidi.IsolateOverride => rtl ? "\u2067\u202E" : "\u2066\u202D",
            UnicodeBidi.Plaintext => "\u2068",
            _ => string.Empty,
        };
    }

    // The bidi control characters that close what BidiOpener opened.
    private static string BidiCloser(ComputedStyle style) => style.UnicodeBidi switch
    {
        UnicodeBidi.Embed or UnicodeBidi.BidiOverride => "\u202C",
        UnicodeBidi.Isolate or UnicodeBidi.Plaintext => "\u2069",
        UnicodeBidi.IsolateOverride => "\u202C\u2069",
        _ => string.Empty,
    };

    // In a vertical line, a character that stands upright takes a cell of 1em along the line (ticket #1294).
    private static ShapedText Shape(InlineItem item, ILayoutContext context)
    {
        var shaped = ShapeRuns(item, context);
        return item.Box.Style.IsVerticalWritingMode ? WithUprightCells(shaped, item.Text, item.Box.Style) : shaped;
    }

    // Each upright character advances by 1em (its vertical advance in an em-square font) and is centred in its cell by its
    // horizontal offset; the paint phase stands it upright there. The other characters keep their advances.
    private static ShapedText WithUprightCells(ShapedText shaped, string text, ComputedStyle style)
    {
        var runs = new List<GlyphRun>(shaped.Runs.Count);
        var width = 0f;
        foreach (var run in shaped.Runs)
        {
            var advances = (float[])run.Advances.Clone();
            var offsets = (Point[])run.Offsets.Clone();
            for (var i = 0; i < run.GlyphIds.Length && i < advances.Length; i++)
            {
                var cluster = i < run.Clusters.Length ? run.Clusters[i] : -1;
                var sameCluster = i > 0 && i - 1 < run.Clusters.Length && run.Clusters[i - 1] == cluster;
                if (cluster < 0 || sameCluster || !VerticalOrientation.IsUpright(style, text, cluster))
                {
                    continue;
                }

                var offset = i < offsets.Length ? offsets[i] : default;
                if (i < offsets.Length)
                {
                    offsets[i] = new Point(offset.X + (run.SizePx - advances[i]) / 2, offset.Y);
                }

                advances[i] = run.SizePx;
            }

            var runWidth = advances.Sum();
            runs.Add(run with { Advances = advances, Offsets = offsets, Width = runWidth });
            width += runWidth;
        }

        return new ShapedText(runs, width);
    }

    // One shaping call per run of one bidi level, in that level's direction; clusters are indices into the item's text. In a
    // vertical line the runs also split where characters turn upright: those are shaped with the font's vertical forms (the
    // OpenType feature vert, CSS Writing Modes 4 §5.1), so CJK punctuation sits where vertical text puts it (ticket #1294).
    private static ShapedText ShapeRuns(InlineItem item, ILayoutContext context)
    {
        var style = item.Box.Style;
        var options = LayoutHelpers.ShapeOptionsOf(style);
        var vertical = style.IsVerticalWritingMode;
        if (item.Levels.Length == 0 && !vertical)
        {
            return context.Shaper.Shape(item.Text, options);
        }

        var text = item.Text;
        int LevelAt(int index) => item.Levels.Length == 0 ? -1 : item.Levels[index];
        bool UprightAt(int index) => vertical && VerticalOrientation.IsUpright(style, text, index);
        var runs = new List<GlyphRun>();
        var width = 0f;
        for (var start = 0; start < text.Length;)
        {
            var level = LevelAt(start);
            var upright = UprightAt(start);
            var end = start + 1;
            while (end < text.Length
                && (char.IsLowSurrogate(text[end]) || (LevelAt(end) == level && UprightAt(end) == upright)))
            {
                end++;
            }

            var rtl = level < 0 ? options.Direction == TextDirection.Rtl : (level & 1) == 1;
            var runOptions = options with { Direction = rtl ? TextDirection.Rtl : TextDirection.Ltr };
            if (upright)
            {
                runOptions = runOptions with { Features = [.. options.Features ?? [], new FontFeature("vert", 1)] };
            }

            var shaped = context.Shaper.Shape(text.AsSpan(start, end - start), runOptions);
            var levelRuns = shaped.Runs.Select(run => new GlyphRun(run.Font, run.SizePx, run.TextStart + start, run.TextLength,
                run.GlyphIds, run.Advances, run.Offsets, [.. run.Clusters.Select(c => c + start)], run.Width)).ToList();
            if (rtl)
            {
                levelRuns.Reverse();
            }

            runs.AddRange(levelRuns);
            width += shaped.Width;
            start = end;
        }

        return new ShapedText(runs, width);
    }

    private sealed record Paragraph(LineBreakKind[] Breaks, bool[] Wrap)
    {
        /// <summary>A break before paragraph index i is allowed, and the content before it may wrap.</summary>
        public bool CanBreakBefore(int index) =>
            index > 0 && index < Breaks.Length && Breaks[index] != LineBreakKind.None && Wrap[index - 1];
    }

    /// <summary>Greedy line breaking: content between two break opportunities moves to the next line as a whole.</summary>
    /// <param name="flow">With layout: places the lines next to the floats as they are broken; null for intrinsic sizes.</param>
    private static List<LineData> BreakLines(List<InlineItem> items, Paragraph paragraph, float available, float percentageBase,
        Func<InlineItem, float> atomicWidth, LineFlow? flow = null)
    {
        var lines = new List<LineData>();
        var line = new LineData([]);
        var pending = new List<Piece>();
        var paragraphIndex = 0;

        // Moves the pending content (everything since the last break opportunity) onto the line, or onto a new line if it
        // does not fit. The start of an inline box stays pending until content follows, so its edge stays with that content.
        void Commit(bool force = false)
        {
            if (pending.Count == 0 || (!force && pending.All(p => p.Item.Kind == InlineItemKind.Open)))
            {
                return;
            }

            var width = pending.Sum(p => p.Width);
            if (line.HasContent && line.Width + width - TrailingSpace(pending) > (flow?.Available ?? available) + Epsilon)
            {
                Finish(forced: false);
            }

            if (!line.HasContent && flow is not null)
            {
                flow.FitDown(width - TrailingSpace(pending));
            }

            if (!line.HasContent)
            {
                TrimLeadingSpace(pending);
            }

            foreach (var piece in pending)
            {
                // Pieces of the same text that follow each other become one.
                if (line.Pieces.Count > 0 && line.Pieces[^1] is var last && last.Item == piece.Item
                    && last.Item.Kind == InlineItemKind.Text && last.End == piece.Start)
                {
                    line.Pieces[^1] = last with { End = piece.End, Width = last.Width + piece.Width };
                }
                else
                {
                    line.Pieces.Add(piece);
                }

                line.Width += piece.Width;
            }

            pending.Clear();
        }

        void Finish(bool forced, bool last = false)
        {
            TrimTrailingSpace(line);
            line.EndsWithForcedBreak = forced;
            lines.Add(line);
            flow?.LineFinished(line, last || forced);
            var stillOpen = new List<InlineBox>(line.OpenAtStart);
            foreach (var piece in line.Pieces)
            {
                if (piece.Item.Kind == InlineItemKind.Open)
                {
                    stillOpen.Add((InlineBox)piece.Item.Box);
                }
                else if (piece.Item.Kind == InlineItemKind.Close)
                {
                    stillOpen.Remove((InlineBox)piece.Item.Box);
                }
            }

            line = new LineData(stillOpen);
        }

        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case InlineItemKind.Text:
                    var start = 0;
                    for (var j = 0; j <= item.Text.Length; j++)
                    {
                        var boundary = j == item.Text.Length || (j > 0 && paragraph.CanBreakBefore(item.ParagraphStart + j));
                        if (j == 0 && paragraph.CanBreakBefore(item.ParagraphStart))
                        {
                            Commit();
                        }

                        if (!boundary)
                        {
                            continue;
                        }

                        if (j > start)
                        {
                            pending.Add(new Piece(item, start, j, Sum(item.Advances, start, j)));
                        }

                        if (j < item.Text.Length)
                        {
                            Commit();
                        }

                        start = j;
                    }

                    paragraphIndex = item.ParagraphStart + item.Text.Length;
                    break;
                case InlineItemKind.Open:
                    if (paragraph.CanBreakBefore(paragraphIndex))
                    {
                        Commit();
                    }

                    var openEdges = BoxModel.ResolveEdges(item.Box.Style, percentageBase);
                    pending.Add(new Piece(item, 0, 0, openEdges.Margin.Left + openEdges.Border.Left + openEdges.Padding.Left));
                    break;
                case InlineItemKind.Close:
                    var closeEdges = BoxModel.ResolveEdges(item.Box.Style, percentageBase);
                    pending.Add(new Piece(item, 0, 0, closeEdges.Margin.Right + closeEdges.Border.Right + closeEdges.Padding.Right));
                    break;
                case InlineItemKind.Atomic:
                    if (paragraph.CanBreakBefore(item.ParagraphStart))
                    {
                        Commit();
                    }

                    pending.Add(new Piece(item, 0, 0, atomicWidth(item)));
                    paragraphIndex = item.ParagraphStart + 1;
                    break;
                case InlineItemKind.OutOfFlow:
                    pending.Add(new Piece(item, 0, 0, 0));
                    break;
                case InlineItemKind.ForcedBreak:
                    Commit(force: true);
                    Finish(forced: true);
                    break;
                case InlineItemKind.Float:
                    flow?.Float(item, line.Width + pending.Sum(p => p.Width),
                        line.HasContent || pending.Any(p => p.Item.Kind is InlineItemKind.Text or InlineItemKind.Atomic));
                    break;
            }
        }

        Commit(force: true);
        if (line.Pieces.Count > 0)
        {
            Finish(forced: false, last: true);
        }

        lines.RemoveAll(l => !l.IsVisible);
        return lines;
    }

    // CSS Overflow 4 §4.1 text-overflow: ellipsis: a line wider than the content box keeps the glyphs that fit before
    // "…" (shaped with the block container's font) and ends with it; atomic inlines that cross the cut are hidden.
    private static LineFragment Ellipsize(LineFragment line, ComputedStyle style, float contentWidth, ILayoutContext context)
    {
        if (RightEdge(line.Children, 0) <= contentWidth + Epsilon)
        {
            return line;
        }

        var shaped = context.Shaper.Shape("\u2026", LayoutHelpers.ShapeOptionsOf(style));
        var metrics = LayoutHelpers.MetricsOf(style, context.Fonts);
        var ellipsis = new List<TextFragment>();
        var x = 0f;
        foreach (var run in shaped.Runs)
        {
            ellipsis.Add(new TextFragment(new Point(x, line.Baseline - metrics.Ascent), new Size(run.Width, metrics.Ascent + metrics.Descent),
                null, style, run, metrics.Ascent));
            x += run.Width;
        }

        return EllipsizeAt(line, ellipsis, contentWidth);
    }

    /// <summary>
    /// The line <paramref name="full"/> cut for text-overflow: ellipsis at <paramref name="visibleRight"/> (the content width,
    /// or the end of a scrolled container's visible part, #1607): the glyphs before the ellipsis and the ellipsis after them;
    /// the line as it is when it ends before that edge.
    /// </summary>
    internal static LineFragment EllipsizeAt(LineFragment full, IReadOnlyList<TextFragment> ellipsis, float visibleRight)
    {
        if (RightEdge(full.Children, 0) <= visibleRight + Epsilon)
        {
            return full;
        }

        var width = ellipsis.Sum(e => e.Size.Width);
        var end = 0f;
        var children = Cut(full.Children, 0, Math.Max(0, visibleRight - width), ref end);
        foreach (var part in ellipsis)
        {
            children.Add(new TextFragment(new Point(end + part.Offset.X, part.Offset.Y), part.Size, null, part.Style, part.Glyphs,
                part.Baseline));
        }

        return new LineFragment(full.Offset, full.Size, children, full.Baseline)
        {
            EndsWithForcedBreak = full.EndsWithForcedBreak,
            Unellipsized = full,
            Ellipsis = ellipsis,
        };
    }

    // The last line of a clamped box (line-clamp, CSS Overflow 4 §4.3) ends with "…" (shaped with the block container's
    // font) right after its last glyph, at the end of the line in its direction: in a left-to-right line after the right
    // edge of its content, in a right-to-left one before its left edge. Where the ellipsis does not fit, the glyphs that do
    // fit stay, as with text-overflow: ellipsis.
    internal static LineFragment EllipsizeClampedLine(LineFragment line, ComputedStyle style, ILayoutContext context)
    {
        var ellipsis = context.Shaper.Shape("\u2026", LayoutHelpers.ShapeOptionsOf(style));
        var width = line.Size.Width;
        List<Fragment> children;
        float x;
        if (style.Direction == Direction.Rtl)
        {
            var start = LeftEdge(line.Children, width);
            if (start - ellipsis.Width >= -Epsilon)
            {
                children = [.. line.Children];
            }
            else
            {
                start = width;
                children = CutLeft(line.Children, 0, Math.Min(width, ellipsis.Width), ref start);
            }

            x = start - ellipsis.Width;
        }
        else
        {
            var end = RightEdge(line.Children, 0);
            if (end + ellipsis.Width <= width + Epsilon)
            {
                children = [.. line.Children];
            }
            else
            {
                end = 0;
                children = Cut(line.Children, 0, Math.Max(0, width - ellipsis.Width), ref end);
            }

            x = end;
        }

        var metrics = LayoutHelpers.MetricsOf(style, context.Fonts);
        foreach (var run in ellipsis.Runs)
        {
            children.Add(new TextFragment(new Point(x, line.Baseline - metrics.Ascent), new Size(run.Width, metrics.Ascent + metrics.Descent),
                null, style, run, metrics.Ascent));
            x += run.Width;
        }

        return new LineFragment(line.Offset, line.Size, children, line.Baseline) { EndsWithForcedBreak = line.EndsWithForcedBreak };
    }

    private static float LeftEdge(IReadOnlyList<Fragment> fragments, float empty)
    {
        var left = empty;
        foreach (var fragment in fragments)
        {
            left = Math.Min(left, fragment.Offset.X);
        }

        return left;
    }

    // The fragments right of limit (line coordinates), the mirror of Cut; start shrinks to the left edge of what is kept.
    // A cut inline box keeps its place and size; only its content is cut.
    private static List<Fragment> CutLeft(IReadOnlyList<Fragment> fragments, float originX, float limit, ref float start)
    {
        var kept = new List<Fragment>();
        foreach (var fragment in fragments)
        {
            var left = originX + fragment.Offset.X;
            var right = left + fragment.Size.Width;
            if (left >= limit - Epsilon)
            {
                kept.Add(fragment);
                start = Math.Min(start, left);
                continue;
            }

            if (right <= limit)
            {
                continue;
            }

            switch (fragment)
            {
                case TextFragment text when CutRunLeft(text.Glyphs, limit - left) is ({ } run, var dropped):
                    kept.Add(new TextFragment(new Point(text.Offset.X + dropped, text.Offset.Y), new Size(run.Width, text.Size.Height), text.Node,
                        text.Style, run, text.Baseline)
                    {
                        Text = text.Text,
                        SourceOffsets = text.SourceOffsets,
                    });
                    start = Math.Min(start, left + dropped);
                    break;
                case BoxFragment { Box: InlineBox } inline:
                    var children = CutLeft(inline.Children, left, limit, ref start);
                    kept.Add(new BoxFragment(inline.Offset, inline.Size, inline.Box, inline.Style, inline.Border, inline.Padding, children,
                        inline.ClipsOverflow, inline.Background));
                    break;
            }
        }

        return kept;
    }

    // The trailing glyphs of a run (its visual right part) left after dropping at least width; null if none is left.
    private static (GlyphRun? Run, float Dropped) CutRunLeft(GlyphRun run, float width)
    {
        var count = 0;
        var dropped = 0f;
        while (count < run.Advances.Length && dropped < width - Epsilon)
        {
            dropped += run.Advances[count];
            count++;
        }

        if (count >= run.Advances.Length)
        {
            return (null, dropped);
        }

        var clusters = run.Clusters[count..];
        var textStart = clusters.Min();
        var textEnd = run.TextStart + run.TextLength;
        foreach (var cluster in run.Clusters[..count])
        {
            if (cluster > textStart && cluster < textEnd)
            {
                textEnd = cluster;
            }
        }

        return (new GlyphRun(run.Font, run.SizePx, textStart, Math.Max(0, textEnd - textStart), run.GlyphIds[count..],
            run.Advances[count..], run.Offsets[count..], clusters, run.Width - dropped), dropped);
    }

    private static float RightEdge(IReadOnlyList<Fragment> fragments, float originX)
    {
        var right = 0f;
        foreach (var fragment in fragments)
        {
            right = Math.Max(right, originX + fragment.Offset.X + fragment.Size.Width);
        }

        return right;
    }

    // The fragments left of limit (line coordinates); end grows to the right edge of what is kept.
    private static List<Fragment> Cut(IReadOnlyList<Fragment> fragments, float originX, float limit, ref float end)
    {
        var kept = new List<Fragment>();
        foreach (var fragment in fragments)
        {
            var left = originX + fragment.Offset.X;
            var right = left + fragment.Size.Width;
            if (right <= limit + Epsilon)
            {
                kept.Add(fragment);
                end = Math.Max(end, right);
                continue;
            }

            if (left >= limit)
            {
                continue;
            }

            switch (fragment)
            {
                case TextFragment text when CutRun(text.Glyphs, limit - left) is { } run:
                    kept.Add(new TextFragment(text.Offset, new Size(run.Width, text.Size.Height), text.Node, text.Style, run, text.Baseline)
                    {
                        Text = text.Text,
                        SourceOffsets = text.SourceOffsets,
                    });
                    end = Math.Max(end, left + run.Width);
                    break;
                case BoxFragment { Box: InlineBox } inline:
                    var innerEnd = left;
                    var children = Cut(inline.Children, left, limit, ref innerEnd);
                    kept.Add(new BoxFragment(inline.Offset, new Size(innerEnd - left, inline.Size.Height), inline.Box, inline.Style,
                        inline.Border, inline.Padding, children, inline.ClipsOverflow, inline.Background));
                    end = Math.Max(end, innerEnd);
                    break;
            }
        }

        return kept;
    }

    // The leading glyphs of a run whose advances fit into width; null if not even the first one does.
    private static GlyphRun? CutRun(GlyphRun run, float width)
    {
        var count = 0;
        var used = 0f;
        while (count < run.Advances.Length && used + run.Advances[count] <= width + Epsilon)
        {
            used += run.Advances[count];
            count++;
        }

        if (count == 0)
        {
            return null;
        }

        var textEnd = count < run.Clusters.Length ? run.Clusters[count] : run.TextStart + run.TextLength;
        return new GlyphRun(run.Font, run.SizePx, run.TextStart, Math.Max(0, textEnd - run.TextStart), run.GlyphIds[..count],
            run.Advances[..count], run.Offsets[..count], run.Clusters[..count], used);
    }

    private static float Sum(float[] advances, int start, int end)
    {
        var sum = 0f;
        for (var i = start; i < end; i++)
        {
            sum += advances[i];
        }

        return sum;
    }

    private static bool IsCollapsible(InlineItem item) =>
        item.Box.Style.WhiteSpaceCollapse is WhiteSpaceCollapse.Collapse or WhiteSpaceCollapse.PreserveBreaks;

    // Width of the collapsible spaces at the end of the pieces: they hang and do not count for fitting.
    private static float TrailingSpace(List<Piece> pieces)
    {
        for (var i = pieces.Count - 1; i >= 0; i--)
        {
            var piece = pieces[i];
            if (piece.Item.Kind is InlineItemKind.Close or InlineItemKind.Open or InlineItemKind.OutOfFlow)
            {
                continue;
            }

            return piece.Item.Kind == InlineItemKind.Text && piece.End > piece.Start && piece.Item.Text[piece.End - 1] == ' '
                && IsCollapsible(piece.Item)
                ? piece.Item.Advances[piece.End - 1]
                : 0;
        }

        return 0;
    }

    private static void TrimLeadingSpace(List<Piece> pieces)
    {
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (piece.Item.Kind is InlineItemKind.Open or InlineItemKind.OutOfFlow)
            {
                continue;
            }

            if (piece.Item.Kind == InlineItemKind.Text && piece.End > piece.Start && piece.Item.Text[piece.Start] == ' '
                && IsCollapsible(piece.Item))
            {
                pieces[i] = piece with { Start = piece.Start + 1, Width = piece.Width - piece.Item.Advances[piece.Start] };
            }

            return;
        }
    }

    private static void TrimTrailingSpace(LineData line)
    {
        var trailing = TrailingSpace(line.Pieces);
        if (trailing == 0)
        {
            return;
        }

        for (var i = line.Pieces.Count - 1; i >= 0; i--)
        {
            var piece = line.Pieces[i];
            if (piece.Item.Kind == InlineItemKind.Text)
            {
                line.Pieces[i] = piece with { End = piece.End - 1, Width = piece.Width - trailing };
                line.Width -= trailing;
                return;
            }
        }
    }

    /// <param name="Edge">Open and Close in visual order: whether this fragment of the inline box draws that side's edge.</param>
    internal readonly record struct Piece(InlineItem Item, int Start, int End, float Width, bool Edge = true);

    /// <param name="OpenAtStart">Inline boxes that started on an earlier line and continue on this one.</param>
    internal sealed class LineData(IReadOnlyList<InlineBox> openAtStart)
    {
        public IReadOnlyList<InlineBox> OpenAtStart { get; } = openAtStart;

        public List<Piece> Pieces { get; } = [];

        public float Width { get; set; }

        public bool EndsWithForcedBreak { get; set; }

        public bool HasContent => Pieces.Any(p => p.Item.Kind is InlineItemKind.Text or InlineItemKind.Atomic);

        /// <summary>
        /// CSS 2.2 §9.4.2: a line with no text, no preserved white space, no atomic inline and no inline box with margins,
        /// borders or padding is treated as zero-height and dropped. A forced break makes a line.
        /// </summary>
        public bool IsVisible => EndsWithForcedBreak
            || Pieces.Any(p => p.Item.Kind == InlineItemKind.Atomic
                || (p.Item.Kind == InlineItemKind.Text && p.End > p.Start)
                || (p.Item.Kind is InlineItemKind.Open or InlineItemKind.Close && p.Width != 0));
    }
}
