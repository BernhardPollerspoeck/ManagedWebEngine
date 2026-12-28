namespace ManagedWebEngine.Dom;

/// <summary>An attribute: a value, not a node.</summary>
public readonly record struct Attribute(string? NamespaceUri, string? Prefix, string LocalName, string Value)
{
    public string QualifiedName => Prefix is null ? LocalName : Prefix + ":" + LocalName;
}

/// <summary>The attributes of an element: a compact array, insertion order kept.</summary>
public sealed class AttributeList
{
    private Attribute[] _items = [];
    private int _count;

    // The identity of each attribute (#1474): a number per added attribute, kept while its value changes, so the bindings can
    // tell an Attr's attribute from a later one of the same name.
    private int[] _ids = [];
    private int _nextId;

    internal AttributeList()
    {
    }

    public int Count => _count;

    public Attribute this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return _items[index];
        }
    }

    public AttributeEnumerator GetEnumerator() => new(_items, _count);

    /// <summary>The identity of the attribute at an index: the same while it stays on the element (its value may change).</summary>
    public int IdAt(int index) => (uint)index < (uint)_count ? _ids[index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// Raised after an attribute left the element, with its identity (<see cref="IdAt"/>) and the attribute as it was then:
    /// the bindings detach the script's Attr of it with its last value.
    /// </summary>
    public event Action<int, Attribute>? Removed;

    internal int IndexOfQualifiedName(string qualifiedName)
    {
        for (var i = 0; i < _count; i++)
        {
            ref readonly var attribute = ref _items[i];
            if (attribute.Prefix is null
                ? string.Equals(attribute.LocalName, qualifiedName, StringComparison.Ordinal)
                : MatchesPrefixed(attribute, qualifiedName))
            {
                return i;
            }
        }

        return -1;
    }

    internal int IndexOf(string? namespaceUri, string localName)
    {
        for (var i = 0; i < _count; i++)
        {
            ref readonly var attribute = ref _items[i];
            if (string.Equals(attribute.NamespaceUri, namespaceUri, StringComparison.Ordinal)
                && string.Equals(attribute.LocalName, localName, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    internal void Add(Attribute attribute)
    {
        if (_count == _items.Length)
        {
            Array.Resize(ref _items, Math.Max(4, _items.Length * 2));
            Array.Resize(ref _ids, _items.Length);
        }

        _ids[_count] = ++_nextId;
        _items[_count++] = attribute;
    }

    internal void SetValue(int index, string value) => _items[index] = _items[index] with { Value = value };

    internal void RemoveAt(int index)
    {
        var (id, removed) = (_ids[index], _items[index]);
        _count--;
        if (index < _count)
        {
            Array.Copy(_items, index + 1, _items, index, _count - index);
            Array.Copy(_ids, index + 1, _ids, index, _count - index);
        }

        _items[_count] = default;
        _ids[_count] = 0;
        Removed?.Invoke(id, removed);
    }

    private static bool MatchesPrefixed(in Attribute attribute, string qualifiedName)
    {
        var prefix = attribute.Prefix!;
        return qualifiedName.Length == prefix.Length + 1 + attribute.LocalName.Length
            && qualifiedName.StartsWith(prefix, StringComparison.Ordinal)
            && qualifiedName[prefix.Length] == ':'
            && qualifiedName.EndsWith(attribute.LocalName, StringComparison.Ordinal);
    }
}

/// <summary>Struct enumerator over an <see cref="AttributeList"/>.</summary>
public struct AttributeEnumerator
{
    private readonly Attribute[] _items;
    private readonly int _count;
    private int _index;

    internal AttributeEnumerator(Attribute[] items, int count)
    {
        _items = items;
        _count = count;
        _index = -1;
    }

    public readonly Attribute Current => _items[_index];

    public bool MoveNext() => ++_index < _count;
}

/// <summary>The class attribute split at ASCII whitespace into interned, unique tokens.</summary>
public readonly struct ClassList
{
    private readonly string[]? _tokens;

    private ClassList(string[] tokens) => _tokens = tokens;

    internal static ClassList Empty => new([]);

    public int Count => _tokens?.Length ?? 0;

    public string this[int index] => (_tokens ?? [])[index];

    /// <summary>Ordinal comparison; quirks-mode case folding is up to the caller.</summary>
    public bool Contains(string className)
    {
        if (_tokens is null)
        {
            return false;
        }

        foreach (var token in _tokens)
        {
            if ((object)token == className || string.Equals(token, className, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static ClassList Parse(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return Empty;
        }

        var parts = value.Split(NameValidation.AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var token = DomNames.Intern(part);
            if (!tokens.Contains(token))
            {
                tokens.Add(token);
            }
        }

        return new ClassList([.. tokens]);
    }
}
