using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Layout.Positioned;
using static ManagedWebEngine.Layout.Inline.InlineFormattingContext;

namespace ManagedWebEngine.Layout.Inline;

/// <summary>
/// Turns one broken line into a <see cref="LineFragment"/>: horizontal positions with text-align, the vertical
/// alignment of inline boxes and atomic inlines (CSS 2.2 §10.8), and the fragments of text, inline boxes and atomics.
/// </summary>
internal sealed class LineBuilder(
    Box container, ILayoutContext context, float contentWidth, float? definiteHeight,
    Dictionary<InlineItem, (LayoutResult Result, Edges Margin)> atomics)
{
    private enum NodeKind : byte { Root, Inline, Text, Atomic, OutOfFlow }

    /// <summary>
    /// Builds the line at the given offset (relative to the container's border box); <paramref name="lineWidth"/> is the
    /// width of the line box, shorter than the content width next to floats.
    /// </summary>
    public LineFragment Build(LineData line, bool isLast, Point offset, float lineWidth)
    {
        // Horizontal: text-align and justification.
        var free = lineWidth - line.Width;
        var align = container.Style.TextAlign;
        var spaces = align == TextAlign.Justify && !isLast ? CountSpaces(line) : 0;
        var extraPerSpace = spaces > 0 && free > 0 ? free / spaces : 0;
        // start and end follow the container's direction; a justified line that is not stretched aligns to the start.
        var rtl = container.Style.Direction == Direction.Rtl;
        var toRight = align switch
        {
            TextAlign.Right => true,
            TextAlign.End => !rtl,
            TextAlign.Start => rtl,
            TextAlign.Justify => rtl && extraPerSpace == 0,
            _ => false,
        };
        var x = align == TextAlign.Center ? Math.Max(0, free / 2) : toRight ? Math.Max(0, free) : 0;

        var (pieces, openAtStart) = VisualOrder(line);
        var root = CreateStrutNode(NodeKind.Root, container, null);
        var stack = new Stack<Node>();
        stack.Push(root);
        foreach (var continued in openAtStart)
        {
            var node = CreateStrutNode(NodeKind.Inline, continued, stack.Peek());
            node.X = x;
            node.Edges = BoxModel.ResolveEdges(continued.Style, contentWidth);
            stack.Peek().Children.Add(node);
            stack.Push(node);
        }

        foreach (var piece in pieces)
        {
            var parent = stack.Peek();
            switch (piece.Item.Kind)
            {
                case InlineItemKind.Open:
                {
                    var node = CreateStrutNode(NodeKind.Inline, piece.Item.Box, parent);
                    node.Edges = BoxModel.ResolveEdges(piece.Item.Box.Style, contentWidth);
                    node.HasStart = piece.Edge;
                    x += piece.Edge ? node.Edges.Margin.Left : 0;
                    node.X = x;
                    x += piece.Edge ? node.Edges.Border.Left + node.Edges.Padding.Left : 0;
                    parent.Children.Add(node);
                    stack.Push(node);
                    break;
                }

                case InlineItemKind.Close when parent.Kind == NodeKind.Inline:
                    x += piece.Edge ? parent.Edges.Padding.Right + parent.Edges.Border.Right : 0;
                    parent.Width = x - parent.X;
                    parent.HasEnd = piece.Edge;
                    x += piece.Edge ? parent.Edges.Margin.Right : 0;
                    stack.Pop();
                    break;
                case InlineItemKind.Text:
                {
                    var spacesInPiece = extraPerSpace > 0 ? CountSpaces(piece) : 0;
                    var node = new Node(NodeKind.Text, piece.Item.Box, parent)
                    {
                        X = x,
                        Width = piece.Width + spacesInPiece * extraPerSpace,
                        Item = piece.Item,
                        Start = piece.Start,
                        End = piece.End,
                        ExtraPerSpace = extraPerSpace,
                        Metrics = LayoutHelpers.MetricsOf(piece.Item.Box.Style, context.Fonts),
                    };
                    parent.Children.Add(node);
                    x += node.Width;
                    break;
                }

                case InlineItemKind.OutOfFlow:
                    // Only the static position (CSS 2.2 §10.3.7): at the pen, at the top of the line.
                    parent.Children.Add(new Node(NodeKind.OutOfFlow, piece.Item.Box, parent) { X = x });
                    break;
                case InlineItemKind.Atomic:
                {
                    var (result, margin) = atomics[piece.Item];
                    var height = result.Fragment.Size.Height;
                    var baseline = result.LastBaseline ?? height;
                    var node = new Node(NodeKind.Atomic, piece.Item.Box, parent)
                    {
                        X = x + margin.Left,
                        Width = result.Fragment.Size.Width,
                        Result = result,
                        Margin = margin,
                        Above = margin.Top + baseline,
                        Below = height - baseline + margin.Bottom,
                    };
                    node.RelShift = VerticalShift(node, parent);
                    parent.Children.Add(node);
                    x += margin.Left + node.Width + margin.Right;
                    break;
                }
            }
        }

        while (stack.Count > 1)
        {
            var unclosed = stack.Pop();
            unclosed.Width = x - unclosed.X;
        }

        // Vertical: the baseline-aligned extents first, then top/bottom-aligned subtrees.
        var above = 0f;
        var below = 0f;
        var aligned = new List<Node>();
        Extents(root, 0, ref above, ref below, aligned);
        foreach (var node in aligned)
        {
            var a = 0f;
            var b = 0f;
            Extents(node, 0, ref a, ref b, null);
            if (a + b > above + below)
            {
                if (node.AlignTop)
                {
                    below = a + b - above;
                }
                else
                {
                    above = a + b - below;
                }
            }
        }

        foreach (var node in aligned)
        {
            var a = 0f;
            var b = 0f;
            Extents(node, 0, ref a, ref b, null);
            node.AbsoluteShift = node.AlignTop ? a - above : below - b;
        }

        var children = new List<Fragment>();
        foreach (var child in root.Children)
        {
            BuildFragments(child, 0, above, 0, 0, children);
        }

        return new LineFragment(offset, new Size(lineWidth, above + below), children, above)
        {
            EndsWithForcedBreak = line.EndsWithForcedBreak,
        };
    }

    /// <summary>
    /// UAX #9 rule L2 for a line with right-to-left content: the text and atomic inlines split into runs of one bidi level,
    /// put into visual order, and the inline boxes around them opened and closed again wherever the order breaks them up.
    /// An inline box draws its start edge on its first visual fragment if it starts on this line, and its end edge on the
    /// last one if it ends here (start is the right side for a right-to-left box). Lines without right-to-left content
    /// stay as they are.
    /// </summary>
    private static (IReadOnlyList<Piece> Pieces, IReadOnlyList<InlineBox> OpenAtStart) VisualOrder(LineData line)
    {
        var leaves = new List<(Piece Piece, byte Level, InlineBox[] Chain)>();
        var chain = new List<InlineBox>(line.OpenAtStart);
        var opened = new HashSet<InlineBox>();
        var closed = new HashSet<InlineBox>();
        foreach (var piece in line.Pieces)
        {
            var item = piece.Item;
            switch (item.Kind)
            {
                case InlineItemKind.Open:
                    chain.Add((InlineBox)item.Box);
                    opened.Add((InlineBox)item.Box);
                    break;
                case InlineItemKind.Close:
                    var index = chain.LastIndexOf((InlineBox)item.Box);
                    if (index >= 0)
                    {
                        chain.RemoveAt(index);
                    }

                    closed.Add((InlineBox)item.Box);
                    break;
                case InlineItemKind.Text when item.Levels.Length > 0:
                    for (var start = piece.Start; start < piece.End;)
                    {
                        var end = start + 1;
                        while (end < piece.End && item.Levels[end] == item.Levels[start])
                        {
                            end++;
                        }

                        var width = 0f;
                        for (var i = start; i < end; i++)
                        {
                            width += item.Advances[i];
                        }

                        leaves.Add((piece with { Start = start, End = end, Width = width }, item.Levels[start], [.. chain]));
                        start = end;
                    }

                    break;
                case InlineItemKind.Atomic when item.Levels.Length > 0:
                    leaves.Add((piece, item.Levels[0], [.. chain]));
                    break;
            }
        }

        if (!leaves.Any(leaf => (leaf.Level & 1) == 1))
        {
            return (line.Pieces, line.OpenAtStart);
        }

        var result = new List<Piece>();
        var current = new List<InlineBox>();
        foreach (var index in BidiReordering.VisualOrder([.. leaves.Select(leaf => leaf.Level)]))
        {
            var target = leaves[index].Chain;
            var common = 0;
            while (common < current.Count && common < target.Length && current[common] == target[common])
            {
                common++;
            }

            while (current.Count > common)
            {
                result.Add(new Piece(new InlineItem(InlineItemKind.Close, current[^1]), 0, 0, 0));
                current.RemoveAt(current.Count - 1);
            }

            for (var k = common; k < target.Length; k++)
            {
                result.Add(new Piece(new InlineItem(InlineItemKind.Open, target[k]), 0, 0, 0));
                current.Add(target[k]);
            }

            result.Add(leaves[index].Piece);
        }

        for (var k = current.Count - 1; k >= 0; k--)
        {
            result.Add(new Piece(new InlineItem(InlineItemKind.Close, current[k]), 0, 0, 0));
        }

        // Edges: only the leftmost and the rightmost fragment of a box can have one.
        foreach (var box in result.Select(p => p.Item).Where(i => i.Kind == InlineItemKind.Open).Select(i => i.Box).Distinct().ToList())
        {
            var ltr = box.Style.Direction == Direction.Ltr;
            var inline = (InlineBox)box;
            var left = ltr ? opened.Contains(inline) : closed.Contains(inline);
            var right = ltr ? closed.Contains(inline) : opened.Contains(inline);
            var first = result.FindIndex(p => p.Item.Kind == InlineItemKind.Open && p.Item.Box == box);
            var last = result.FindLastIndex(p => p.Item.Kind == InlineItemKind.Close && p.Item.Box == box);
            for (var i = 0; i < result.Count; i++)
            {
                if (result[i].Item.Box == box && result[i].Item.Kind is InlineItemKind.Open or InlineItemKind.Close)
                {
                    result[i] = result[i] with { Edge = (i == first && left) || (i == last && right) };
                }
            }
        }

        return (result, []);
    }

    private Node CreateStrutNode(NodeKind kind, Box box, Node? parent)
    {
        var metrics = LayoutHelpers.MetricsOf(box.Style, context.Fonts);
        var lineHeight = LayoutHelpers.LineHeightOf(box.Style, metrics);
        var halfLeading = (lineHeight - (metrics.Ascent + metrics.Descent)) / 2;
        var node = new Node(kind, box, parent)
        {
            Metrics = metrics,
            LineHeight = lineHeight,
            Above = metrics.Ascent + halfLeading,
            Below = lineHeight - metrics.Ascent - halfLeading,
        };
        if (parent is not null)
        {
            node.RelShift = VerticalShift(node, parent);
        }

        return node;
    }

    // The node's baseline relative to its parent's baseline (positive = down); top and bottom are resolved later.
    private static float VerticalShift(Node node, Node parent)
    {
        var align = node.Box.Style.VerticalAlign;
        var parentStyle = parent.Box.Style;
        switch (align.Kind)
        {
            case VerticalAlignKind.Sub:
                return parentStyle.FontSize / 5;
            case VerticalAlignKind.Super:
                return -parentStyle.FontSize / 3;
            case VerticalAlignKind.Middle:
                return -parent.Metrics.XHeight / 2 + (node.Above - node.Below) / 2;
            case VerticalAlignKind.TextTop:
                return -parent.Metrics.Ascent + node.Above;
            case VerticalAlignKind.TextBottom:
                return parent.Metrics.Descent - node.Below;
            case VerticalAlignKind.Length:
                return -align.Value;
            case VerticalAlignKind.Percentage:
                return -align.Value / 100f * node.LineHeight;
            case VerticalAlignKind.Top:
                node.AlignTop = true;
                return 0;
            case VerticalAlignKind.Bottom:
                node.AlignBottom = true;
                return 0;
            default:
                return 0;
        }
    }

    // Extents above and below the root baseline of a subtree; top/bottom-aligned subtrees are collected instead.
    private static void Extents(Node node, float shift, ref float above, ref float below, List<Node>? aligned)
    {
        if (node.Kind != NodeKind.Text)
        {
            above = Math.Max(above, node.Above - shift);
            below = Math.Max(below, node.Below + shift);
        }

        foreach (var child in node.Children)
        {
            if (child.Kind == NodeKind.OutOfFlow)
            {
                continue;
            }

            if (aligned is not null && (child.AlignTop || child.AlignBottom))
            {
                aligned.Add(child);
                continue;
            }

            Extents(child, shift + child.RelShift, ref above, ref below, aligned);
        }
    }

    // Fragments with offsets relative to the parent fragment (the line, or the inline box around them).
    private void BuildFragments(Node node, float parentShift, float lineBaseline, float originX, float originY, List<Fragment> output)
    {
        var shift = node.AlignTop || node.AlignBottom ? node.AbsoluteShift : parentShift + node.RelShift;
        var baselineY = lineBaseline + shift;
        var relative = LayoutHelpers.RelativeOffset(node.Box.Style, contentWidth, definiteHeight);
        switch (node.Kind)
        {
            case NodeKind.Atomic:
            {
                var top = baselineY - node.Above + node.Margin.Top;
                output.Add(LayoutHelpers.MoveTo(node.Result!.Fragment, new Point(node.X - originX + relative.X, top - originY + relative.Y)));
                return;
            }

            case NodeKind.Text:
                BuildText(node, baselineY, originX, originY, output);
                return;
            case NodeKind.OutOfFlow:
                output.Add(PositionedLayout.Placeholder(node.Box, new Point(node.X - originX, -originY)));
                return;
            default:
            {
                var edges = node.Edges;
                var border = new Edges(edges.Border.Top, node.HasEnd ? edges.Border.Right : 0, edges.Border.Bottom,
                    node.HasStart ? edges.Border.Left : 0);
                var padding = new Edges(edges.Padding.Top, node.HasEnd ? edges.Padding.Right : 0, edges.Padding.Bottom,
                    node.HasStart ? edges.Padding.Left : 0);
                var top = baselineY - node.Metrics.Ascent - padding.Top - border.Top;
                var height = node.Metrics.Ascent + node.Metrics.Descent + padding.Top + padding.Bottom + border.Top + border.Bottom;
                var children = new List<Fragment>();
                foreach (var child in node.Children)
                {
                    BuildFragments(child, shift, lineBaseline, node.X, top, children);
                }

                output.Add(new BoxFragment(new Point(node.X - originX + relative.X, top - originY + relative.Y),
                    new Size(Math.Max(0, node.Width), height), node.Box, node.Box.Style, border, padding, children, false,
                    node.Box.Background));
                return;
            }
        }
    }

    // One text fragment per glyph run of the slice; justification widens the spaces.
    private static void BuildText(Node node, float baselineY, float originX, float originY, List<Fragment> pieces)
    {
        var item = node.Item!;
        var style = item.Box.Style;
        var ascent = node.Metrics.Ascent;
        var height = ascent + node.Metrics.Descent;
        var x = node.X;
        foreach (var run in item.Shaped!.Runs)
        {
            var slice = Slice(run, item.Text, node.Start, node.End, node.ExtraPerSpace);
            if (slice is null)
            {
                continue;
            }

            pieces.Add(new TextFragment(new Point(x - originX, baselineY - ascent - originY), new Size(slice.Width, height),
                item.Box.Node, style, slice, ascent)
            {
                Text = item.Text,
                SourceOffsets = item.SourceOffsets,
            });
            x += slice.Width;
        }
    }

    private static GlyphRun? Slice(GlyphRun run, string text, int start, int end, float extraPerSpace)
    {
        var indices = new List<int>();
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            if (run.Clusters[g] >= start && run.Clusters[g] < end)
            {
                indices.Add(g);
            }
        }

        if (indices.Count == 0)
        {
            return null;
        }

        var glyphs = new ushort[indices.Count];
        var advances = new float[indices.Count];
        var offsets = new Point[indices.Count];
        var clusters = new int[indices.Count];
        var width = 0f;
        for (var i = 0; i < indices.Count; i++)
        {
            var g = indices[i];
            glyphs[i] = run.GlyphIds[g];
            advances[i] = run.Advances[g] + (text[run.Clusters[g]] == ' ' ? extraPerSpace : 0);
            offsets[i] = run.Offsets[g];
            clusters[i] = run.Clusters[g];
            width += advances[i];
        }

        var textStart = Math.Max(run.TextStart, start);
        var textEnd = Math.Min(run.TextStart + run.TextLength, end);
        return new GlyphRun(run.Font, run.SizePx, textStart, Math.Max(0, textEnd - textStart), glyphs, advances, offsets, clusters, width)
        {
            Synthesis = run.Synthesis,
        };
    }

    private static int CountSpaces(LineData line) =>
        line.Pieces.Where(p => p.Item.Kind == InlineItemKind.Text).Sum(CountSpaces);

    private static int CountSpaces(Piece piece)
    {
        var count = 0;
        for (var i = piece.Start; i < piece.End; i++)
        {
            if (piece.Item.Text[i] == ' ')
            {
                count++;
            }
        }

        return count;
    }

    private sealed class Node(NodeKind kind, Box box, Node? parent)
    {
        public NodeKind Kind { get; } = kind;

        public Box Box { get; } = box;

        public Node? Parent { get; } = parent;

        public List<Node> Children { get; } = [];

        public float X { get; set; }

        public float Width { get; set; }

        /// <summary>Baseline relative to the parent's baseline, positive = down.</summary>
        public float RelShift { get; set; }

        /// <summary>For top/bottom-aligned nodes: baseline relative to the line's baseline.</summary>
        public float AbsoluteShift { get; set; }

        public bool AlignTop { get; set; }

        public bool AlignBottom { get; set; }

        /// <summary>Layout bounds above and below the own baseline.</summary>
        public float Above { get; set; }

        public float Below { get; set; }

        public FontMetrics Metrics { get; set; }

        public float LineHeight { get; set; }

        public BoxEdges Edges { get; set; }

        public bool HasStart { get; set; }

        public bool HasEnd { get; set; }

        public InlineItem? Item { get; init; }

        public int Start { get; init; }

        public int End { get; init; }

        public float ExtraPerSpace { get; init; }

        public LayoutResult? Result { get; init; }

        public Edges Margin { get; init; }
    }
}
