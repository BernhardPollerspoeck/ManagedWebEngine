using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The positions of a parent's element children for :nth-child(), :nth-last-child(), :nth-of-type() and their kin (#1619):
/// built in one pass on first use and kept in the parent's <see cref="Node.ChildIndexCache"/>, which the DOM drops on every
/// insertion and removal of a child. Without it every match counted the siblings again, quadratic on long lists.
/// </summary>
internal sealed class ChildIndexes
{
    private readonly Dictionary<Element, int> _slots;
    private readonly int[] _ofType;
    private readonly int[] _lastOfType;

    private ChildIndexes(Node parent)
    {
        var children = new List<Element>();
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                children.Add(element);
            }
        }

        _slots = new Dictionary<Element, int>(children.Count, ReferenceEqualityComparer.Instance);
        _ofType = new int[children.Count];
        _lastOfType = new int[children.Count];
        var counts = new Dictionary<(string LocalName, string? NamespaceUri), int>();
        for (var i = 0; i < children.Count; i++)
        {
            _slots[children[i]] = i;
            var key = (children[i].LocalName, children[i].NamespaceUri);
            counts[key] = _ofType[i] = counts.GetValueOrDefault(key) + 1;
        }

        for (var i = 0; i < children.Count; i++)
        {
            _lastOfType[i] = counts[(children[i].LocalName, children[i].NamespaceUri)] - _ofType[i] + 1;
        }

        Count = children.Count;
    }

    private int Count { get; }

    /// <summary>
    /// The 1-based position of <paramref name="element"/> among its element siblings, from the end with
    /// <paramref name="backwards"/> false, among those of its own type with <paramref name="sameType"/>.
    /// </summary>
    public static int Of(Element element, bool backwards, bool sameType)
    {
        if (element.ParentNode is not { } parent)
        {
            return 1;
        }

        if (parent.ChildIndexCache is not ChildIndexes indexes || !indexes._slots.ContainsKey(element))
        {
            indexes = new ChildIndexes(parent);
            parent.ChildIndexCache = indexes;
        }

        var slot = indexes._slots[element];
        return (backwards, sameType) switch
        {
            (true, false) => slot + 1,
            (false, false) => indexes.Count - slot,
            (true, true) => indexes._ofType[slot],
            _ => indexes._lastOfType[slot],
        };
    }
}
