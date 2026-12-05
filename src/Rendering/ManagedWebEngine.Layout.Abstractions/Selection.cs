using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Layout;

/// <summary>A position in the data of a DOM text node: before the UTF-16 unit at <paramref name="Offset"/>.</summary>
public readonly record struct TextPosition(Node Node, int Offset);

/// <summary>
/// A highlighted match of find in page (#1297): painted under the text it covers like a selection, in yellow, the active
/// match in orange; the text keeps its colour. The selection is painted over it.
/// </summary>
public readonly record struct TextHighlight(TextRange Range, bool Active);

/// <summary>A DOM range between two text positions; <see cref="Start"/> is at or before <see cref="End"/> in tree order.</summary>
public sealed record TextRange
{
    private TextRange(TextPosition start, TextPosition end)
    {
        Start = start;
        End = end;
    }

    public TextPosition Start { get; }

    public TextPosition End { get; }

    public bool IsCollapsed => Start == End;

    /// <summary>The range between two positions in either order (an anchor and a focus).</summary>
    public static TextRange Between(TextPosition a, TextPosition b) => Compare(a, b) <= 0 ? new(a, b) : new(b, a);

    /// <summary>
    /// The selected part of a text node's data: from <paramref name="start"/> to <paramref name="end"/> (exclusive;
    /// int.MaxValue for "to the end"). False if the node lies outside the range or nothing of it is selected.
    /// </summary>
    public bool TryGetSpan(Node node, out int start, out int end)
    {
        ArgumentNullException.ThrowIfNull(node);
        start = 0;
        end = 0;
        if (IsCollapsed || CompareTreeOrder(node, Start.Node) < 0 || CompareTreeOrder(node, End.Node) > 0)
        {
            return false;
        }

        start = node == Start.Node ? Start.Offset : 0;
        end = node == End.Node ? End.Offset : int.MaxValue;
        return start < end;
    }

    /// <summary>Negative if <paramref name="a"/> comes first in tree order, 0 if equal, positive if it comes later.</summary>
    public static int Compare(TextPosition a, TextPosition b) =>
        a.Node == b.Node ? a.Offset.CompareTo(b.Offset) : CompareTreeOrder(a.Node, b.Node);

    /// <summary>
    /// Flat tree order of two nodes (CSS Scoping 2.2, the order the text is rendered and selected in: a host's shadow tree with
    /// its slotted content, which is the DOM tree order without shadow roots): an ancestor comes before its descendants. Nodes
    /// of different trees compare as equal.
    /// </summary>
    public static int CompareTreeOrder(Node a, Node b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a == b)
        {
            return 0;
        }

        var pathA = PathFromRoot(a);
        var pathB = PathFromRoot(b);
        if (pathA[0] != pathB[0])
        {
            return 0;
        }

        var i = 0;
        while (i < pathA.Count && i < pathB.Count && pathA[i] == pathB[i])
        {
            i++;
        }

        if (i == pathA.Count)
        {
            return -1;
        }

        if (i == pathB.Count)
        {
            return 1;
        }

        foreach (var child in pathA[i - 1].FlatTreeChildren)
        {
            if (child == pathA[i])
            {
                return -1;
            }

            if (child == pathB[i])
            {
                return 1;
            }
        }

        return 1;
    }

    private static List<Node> PathFromRoot(Node node)
    {
        var path = new List<Node>();
        for (var current = node; current is not null; current = current.FlatTreeParent)
        {
            path.Add(current);
        }

        path.Reverse();
        return path;
    }
}
