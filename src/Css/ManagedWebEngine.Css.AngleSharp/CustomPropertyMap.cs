using System.Collections;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The computed custom properties of an element (#1617): a reference to the map of its parent (or of its element, for a
/// pseudo-element) and only the values the element itself declares; a null value hides the parent's (the guaranteed-invalid
/// value). A lookup walks the chain; counting and enumerating (getComputedStyle, the equality of two maps of different
/// parents) flatten it once. A chain longer than <see cref="MaxDepth"/> is flattened into a new root, so a lookup stays short.
/// </summary>
internal sealed class CustomPropertyMap : IReadOnlyDictionary<string, string>, IEquatable<IReadOnlyDictionary<string, string>>
{
    public const int MaxDepth = 16;

    private readonly IReadOnlyDictionary<string, string>? _parent;
    private readonly Dictionary<string, string?> _own;
    private readonly int _depth;
    private Dictionary<string, string>? _flat;

    public CustomPropertyMap(IReadOnlyDictionary<string, string> parent, Dictionary<string, string?> own)
    {
        var depth = parent is CustomPropertyMap chained ? chained._depth + 1 : 1;
        if (depth > MaxDepth)
        {
            // Flatten: the parent's values with the own ones on top, as a new root.
            var flat = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (name, value) in parent)
            {
                flat[name] = value;
            }

            foreach (var (name, value) in own)
            {
                flat[name] = value;
            }

            _parent = null;
            _own = flat;
            _depth = 0;
            return;
        }

        _parent = parent is CustomPropertyMap || parent.Count > 0 ? parent : null;
        _own = own;
        _depth = depth;
    }

    public IReadOnlyDictionary<string, string>? Parent => _parent;

    public bool TryGetValue(string key, out string value)
    {
        if (_own.TryGetValue(key, out var own))
        {
            value = own!;
            return own is not null;
        }

        if (_parent is not null)
        {
            return _parent.TryGetValue(key, out value!);
        }

        value = null!;
        return false;
    }

    public string this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    public int Count => Flat.Count;

    public IEnumerable<string> Keys => Flat.Keys;

    public IEnumerable<string> Values => Flat.Values;

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => Flat.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private Dictionary<string, string> Flat => _flat ??= Flatten();

    private Dictionary<string, string> Flatten()
    {
        var flat = _parent is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(_parent, StringComparer.Ordinal);
        foreach (var (name, value) in _own)
        {
            if (value is null)
            {
                flat.Remove(name);
            }
            else
            {
                flat[name] = value;
            }
        }

        return flat;
    }

    /// <summary>
    /// Whether the maps hold the same values. Two maps over equal parents with the same own values are equal without
    /// flattening: the usual case of an element restyled with the same declarations. Otherwise the values are compared.
    /// </summary>
    public bool Equals(IReadOnlyDictionary<string, string>? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        if (other is CustomPropertyMap map && map._own.Count == _own.Count && SameParent(_parent, map._parent))
        {
            var same = true;
            foreach (var (name, value) in _own)
            {
                if (!map._own.TryGetValue(name, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return true;
            }
        }

        return SameValues(this, other);
    }

    private static bool SameParent(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b) =>
        ReferenceEquals(a, b) || (a is CustomPropertyMap map ? map.Equals(b) : b is CustomPropertyMap other ? other.Equals(a) : a is not null && b is not null && SameValues(a, b));

    private static bool SameValues(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        foreach (var (name, value) in a)
        {
            if (!b.TryGetValue(name, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is IReadOnlyDictionary<string, string> other && Equals(other);

    // Order-independent, as the computed style's own hash of its custom properties.
    public override int GetHashCode()
    {
        var hash = Count;
        foreach (var name in Keys)
        {
            hash ^= StringComparer.Ordinal.GetHashCode(name);
        }

        return hash;
    }
}
