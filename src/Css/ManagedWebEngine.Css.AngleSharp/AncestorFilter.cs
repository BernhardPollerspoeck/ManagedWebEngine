using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// A counting Bloom filter over the tag, id and classes of the ancestors of the element being styled (#1619). The style
/// traversal pushes an element before it descends into its children and pops it afterwards; a rule whose selector needs an
/// ancestor key the filter does not hold cannot match, and is dropped without walking up the ancestors. Keys are hashed
/// case-insensitively, so the filter holds a superset of what any document mode compares: it only ever says "maybe".
/// </summary>
internal sealed class AncestorFilter
{
    private const int Bits = 12;
    private const int Mask = (1 << Bits) - 1;

    private readonly byte[] _counters = new byte[1 << Bits];
    private readonly List<int> _hashes = [];
    private readonly List<int> _frames = [];

    /// <summary>A filter of the shadow-including ancestors of <paramref name="element"/>, for an element styled on its own.</summary>
    public static AncestorFilter ForAncestorsOf(Element element)
    {
        var filter = new AncestorFilter();
        var ancestors = new List<Element>();
        for (var node = element.ParentNode; node is not null; node = node.ParentNode ?? (node as ShadowRoot)?.Host)
        {
            if (node is Element ancestor)
            {
                ancestors.Add(ancestor);
            }
        }

        for (var i = ancestors.Count - 1; i >= 0; i--)
        {
            filter.Push(ancestors[i]);
        }

        return filter;
    }

    /// <summary>The number of elements pushed and not popped yet.</summary>
    public int Depth => _frames.Count;

    public void Push(Element element)
    {
        _frames.Add(_hashes.Count);
        Add(TagHash(element.LocalName));
        if (element.Id is { Length: > 0 } id)
        {
            Add(IdHash(id));
        }

        var classes = element.ClassList;
        for (var i = 0; i < classes.Count; i++)
        {
            Add(ClassHash(classes[i]));
        }
    }

    /// <summary>Takes the element pushed last out again.</summary>
    public void Pop()
    {
        var start = _frames[^1];
        _frames.RemoveAt(_frames.Count - 1);
        for (var i = start; i < _hashes.Count; i++)
        {
            var hash = _hashes[i];
            Decrement(hash & Mask);
            Decrement((hash >> Bits) & Mask);
        }

        _hashes.RemoveRange(start, _hashes.Count - start);
    }

    /// <summary>False if some of the hashes is certainly not among the pushed elements' keys.</summary>
    public bool MayContainAll(int[] hashes)
    {
        foreach (var hash in hashes)
        {
            if (_counters[hash & Mask] == 0 || _counters[(hash >> Bits) & Mask] == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The keys a selector needs on ancestors of its subject: the tags, ids and classes of the compounds that stand left of a
    /// child or descendant combinator (each is an ancestor of the subject). Null when there are none.
    /// </summary>
    public static int[]? HashesOf(ComplexSelector selector)
    {
        List<int>? hashes = null;
        for (var i = 0; i < selector.Combinators.Count; i++)
        {
            if (selector.Combinators[i] is not (Combinator.Child or Combinator.Descendant))
            {
                // A compound left of a sibling combinator is a sibling of the subject or of one of its ancestors.
                continue;
            }

            foreach (var simple in selector.Compounds[i].Simple)
            {
                int? hash = simple switch
                {
                    TypeSelector { LocalName: not "*" } type => TagHash(type.LocalName),
                    IdSelector id => IdHash(id.Id),
                    ClassSelector @class => ClassHash(@class.ClassName),
                    _ => null,
                };
                if (hash is { } value)
                {
                    (hashes ??= []).Add(value);
                }
            }
        }

        return hashes?.Distinct().ToArray();
    }

    private static int TagHash(string name) => HashCode.Combine(1, string.GetHashCode(name, StringComparison.OrdinalIgnoreCase));

    private static int IdHash(string id) => HashCode.Combine(2, string.GetHashCode(id, StringComparison.OrdinalIgnoreCase));

    private static int ClassHash(string name) => HashCode.Combine(3, string.GetHashCode(name, StringComparison.OrdinalIgnoreCase));

    private void Add(int hash)
    {
        _hashes.Add(hash);
        Increment(hash & Mask);
        Increment((hash >> Bits) & Mask);
    }

    private void Increment(int index)
    {
        // A saturated counter stays: it can no longer tell how many keys it holds, so it keeps saying "maybe".
        if (_counters[index] != byte.MaxValue)
        {
            _counters[index]++;
        }
    }

    private void Decrement(int index)
    {
        if (_counters[index] != byte.MaxValue)
        {
            _counters[index]--;
        }
    }
}
