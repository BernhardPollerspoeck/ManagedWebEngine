namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The value representation: a JS value is a boxed CLR <see cref="object"/>: <see cref="double"/> (number),
/// <see cref="string"/>, <see cref="bool"/>, <see cref="Undefined.Value"/>, <c>null</c> (JS null), a <see cref="JsSymbol"/> or a
/// <see cref="JsObject"/>. A property key is a <see cref="string"/> or a <see cref="JsSymbol"/>.
/// </summary>
internal sealed class Undefined
{
    public static readonly Undefined Value = new();

    private Undefined()
    {
    }

    public override string ToString() => "undefined";
}

/// <summary>A Symbol value: identity is the reference; the well-known symbols are shared by every realm.</summary>
internal sealed class JsSymbol(object description)
{
    public static readonly JsSymbol AsyncDispose = new("Symbol.asyncDispose");
    public static readonly JsSymbol AsyncIterator = new("Symbol.asyncIterator");
    public static readonly JsSymbol Dispose = new("Symbol.dispose");
    public static readonly JsSymbol HasInstance = new("Symbol.hasInstance");
    public static readonly JsSymbol IsConcatSpreadable = new("Symbol.isConcatSpreadable");
    public static readonly JsSymbol Iterator = new("Symbol.iterator");
    public static readonly JsSymbol Match = new("Symbol.match");
    public static readonly JsSymbol MatchAll = new("Symbol.matchAll");
    public static readonly JsSymbol Replace = new("Symbol.replace");
    public static readonly JsSymbol Search = new("Symbol.search");
    public static readonly JsSymbol Species = new("Symbol.species");
    public static readonly JsSymbol Split = new("Symbol.split");
    public static readonly JsSymbol ToPrimitive = new("Symbol.toPrimitive");
    public static readonly JsSymbol ToStringTag = new("Symbol.toStringTag");
    public static readonly JsSymbol Unscopables = new("Symbol.unscopables");

    public static readonly JsSymbol[] WellKnown =
        [AsyncDispose, AsyncIterator, Dispose, HasInstance, IsConcatSpreadable, Iterator, Match, MatchAll, Replace, Search, Species, Split, ToPrimitive, ToStringTag, Unscopables];

    /// <summary>The [[Description]]: a string or <see cref="Undefined.Value"/>.</summary>
    public object Description { get; } = description;

    /// <summary>SymbolDescriptiveString.</summary>
    public override string ToString() => "Symbol(" + (Description as string ?? string.Empty) + ")";
}

/// <summary>The value of a let/const/class binding before its declaration ran (the temporal dead zone).</summary>
internal sealed class Hole
{
    public static readonly Hole Value = new();
}

[Flags]
internal enum PropertyFlags
{
    None = 0,
    Writable = 1,
    Enumerable = 2,
    Configurable = 4,
    Accessor = 8,
    All = Writable | Enumerable | Configurable,
}

/// <summary>An own property: a data value, or a getter and setter.</summary>
internal sealed class PropertySlot(object value, PropertyFlags flags)
{
    public object Value = value;
    public PropertyFlags Flags = flags;
    public object Getter = Undefined.Value;
    public object Setter = Undefined.Value;

    public bool IsAccessor => (Flags & PropertyFlags.Accessor) != 0;
}

/// <summary>A Property Descriptor (ECMA-262 6.2.6): each field may be absent; the argument and result of [[DefineOwnProperty]].</summary>
internal sealed class PropertyDescriptor
{
    public object Value = Undefined.Value;
    public bool HasValue;
    public object Getter = Undefined.Value;
    public bool HasGet;
    public object Setter = Undefined.Value;
    public bool HasSet;
    public bool? Writable;
    public bool? Enumerable;
    public bool? Configurable;

    public bool IsAccessor => HasGet || HasSet;

    public bool IsData => HasValue || Writable is not null;

    /// <summary>A complete descriptor of an existing slot.</summary>
    public static PropertyDescriptor FromSlot(PropertySlot slot) => slot.IsAccessor
        ? new() { Getter = slot.Getter, HasGet = true, Setter = slot.Setter, HasSet = true, Enumerable = (slot.Flags & PropertyFlags.Enumerable) != 0, Configurable = (slot.Flags & PropertyFlags.Configurable) != 0 }
        : new() { Value = slot.Value, HasValue = true, Writable = (slot.Flags & PropertyFlags.Writable) != 0, Enumerable = (slot.Flags & PropertyFlags.Enumerable) != 0, Configurable = (slot.Flags & PropertyFlags.Configurable) != 0 };

    /// <summary>A data descriptor with every field.</summary>
    public static PropertyDescriptor Data(object value, PropertyFlags flags) => FromSlot(new PropertySlot(value, flags));

    /// <summary>CompletePropertyDescriptor, as a slot.</summary>
    public PropertySlot ToSlot()
    {
        var flags = (Enumerable == true ? PropertyFlags.Enumerable : 0) | (Configurable == true ? PropertyFlags.Configurable : 0);
        return IsAccessor
            ? new PropertySlot(Undefined.Value, flags | PropertyFlags.Accessor) { Getter = Getter, Setter = Setter }
            : new PropertySlot(Value, flags | (Writable == true ? PropertyFlags.Writable : 0));
    }

    /// <summary>
    /// ValidateAndApplyPropertyDescriptor (10.1.6.3): with <paramref name="target"/> null it only validates (IsCompatiblePropertyDescriptor).
    /// </summary>
    public static bool ValidateAndApply(JsObject? target, object key, bool extensible, PropertyDescriptor d, PropertySlot? current)
    {
        if (current is null)
        {
            if (!extensible)
            {
                return false;
            }

            target?.DefineOwnKey(key, d.ToSlot());
            return true;
        }

        var accessor = d.IsAccessor;
        if ((current.Flags & PropertyFlags.Configurable) == 0)
        {
            if (d.Configurable == true || (d.Enumerable is { } e && e != ((current.Flags & PropertyFlags.Enumerable) != 0)))
            {
                return false;
            }

            if (accessor != current.IsAccessor && (accessor || d.IsData))
            {
                return false;
            }

            if (current.IsAccessor)
            {
                if ((d.HasGet && !Operations.SameValue(d.Getter, current.Getter)) || (d.HasSet && !Operations.SameValue(d.Setter, current.Setter)))
                {
                    return false;
                }
            }
            else if ((current.Flags & PropertyFlags.Writable) == 0)
            {
                if (d.Writable == true || (d.HasValue && !Operations.SameValue(d.Value, current.Value)))
                {
                    return false;
                }
            }
        }

        if (target is null)
        {
            return true;
        }

        var newFlags = current.Flags;
        void SetFlag(PropertyFlags flag, bool? on)
        {
            if (on is { } v)
            {
                newFlags = v ? newFlags | flag : newFlags & ~flag;
            }
        }

        SetFlag(PropertyFlags.Enumerable, d.Enumerable);
        SetFlag(PropertyFlags.Configurable, d.Configurable);
        PropertySlot updated;
        if (accessor)
        {
            updated = current.IsAccessor
                ? new PropertySlot(Undefined.Value, newFlags) { Getter = d.HasGet ? d.Getter : current.Getter, Setter = d.HasSet ? d.Setter : current.Setter }
                : new PropertySlot(Undefined.Value, (newFlags & ~PropertyFlags.Writable) | PropertyFlags.Accessor) { Getter = d.Getter, Setter = d.Setter };
        }
        else if (current.IsAccessor && d.IsData)
        {
            updated = new PropertySlot(d.Value, (newFlags & ~PropertyFlags.Accessor) | (d.Writable == true ? PropertyFlags.Writable : 0));
        }
        else
        {
            SetFlag(PropertyFlags.Writable, d.Writable);
            updated = new PropertySlot(d.HasValue ? d.Value : current.Value, newFlags) { Getter = current.Getter, Setter = current.Setter };
        }

        target.DefineOwnKey(key, updated);
        return true;
    }
}

/// <summary>
/// A hidden class (#1419): the string keys of an object's named properties in creation order, each with its index in the
/// object's slot array. Objects that get the same keys in the same order share their shapes: adding a key follows a
/// transition cached on the parent shape (weakly: unused shapes are collected). A shape holds no
/// attributes (they stay in the <see cref="PropertySlot"/>) and no prototype (the inline caches check it apart). Shapes are
/// shared by every realm and thread, so transitions are locked.
/// </summary>
internal sealed class Shape
{
    /// <summary>More named properties than this and an object goes to dictionary mode.</summary>
    public const int MaxProperties = 64;

    private const int MinPruneAt = 64;

    /// <summary>The empty shape of ordinary objects: its descendants are cacheable by the inline caches.</summary>
    public static readonly Shape Root = new(null, null, true);

    /// <summary>The empty shape of exotic objects (own properties besides the slots): never cached by an inline cache.</summary>
    public static readonly Shape ExoticRoot = new(null, null, false);

    /// <summary>
    /// Raised on every structural change of an object that is some object's prototype (a key added or deleted, its
    /// prototype changed, dictionary mode): the inline cache entries of prototype hits hold the epoch they were made in.
    /// </summary>
    public static int Epoch;

    private Dictionary<string, WeakReference<Shape>>? _transitions;
    private int _pruneAt = MinPruneAt;
    private string[]? _keys;
    private Dictionary<string, int>? _table;

    private Shape(Shape? parent, string? key, bool cacheable)
    {
        Parent = parent;
        Key = key;
        Count = parent is null ? 0 : parent.Count + 1;
        Cacheable = cacheable;
    }

    public Shape? Parent { get; }

    /// <summary>The key this shape added to its parent (its index is <see cref="Count"/> - 1).</summary>
    public string? Key { get; }

    public int Count { get; }

    public bool Cacheable { get; }

    /// <summary>The keys in creation order.</summary>
    public string[] Keys
    {
        get
        {
            if (_keys is { } keys)
            {
                return keys;
            }

            keys = new string[Count];
            for (var s = this; s.Key is not null; s = s.Parent!)
            {
                keys[s.Count - 1] = s.Key;
            }

            return _keys = keys;
        }
    }

    /// <summary>The slot index of a key, or -1.</summary>
    public int IndexOf(string key)
    {
        if (Count <= 8)
        {
            for (var s = this; s.Key is not null; s = s.Parent!)
            {
                if (ReferenceEquals(s.Key, key) || string.Equals(s.Key, key, StringComparison.Ordinal))
                {
                    return s.Count - 1;
                }
            }

            return -1;
        }

        var table = _table;
        if (table is null)
        {
            var keys = Keys;
            table = new Dictionary<string, int>(keys.Length, StringComparer.Ordinal);
            for (var i = 0; i < keys.Length; i++)
            {
                table[keys[i]] = i;
            }

            _table = table;
        }

        return table.TryGetValue(key, out var index) ? index : -1;
    }

    /// <summary>
    /// The shape with one more key: the cached transition, made on first use. Transitions are held weakly: a shape that no
    /// object and no inline cache uses any more is collected with its realm's objects, and the transitions of collected
    /// shapes are pruned whenever the table has doubled since the last pruning, so it stays proportional to what is alive.
    /// </summary>
    public Shape Add(string key)
    {
        lock (this)
        {
            _transitions ??= new Dictionary<string, WeakReference<Shape>>(StringComparer.Ordinal);
            if (_transitions.TryGetValue(key, out var weak))
            {
                if (weak.TryGetTarget(out var existing))
                {
                    return existing;
                }

                var again = new Shape(this, key, Cacheable);
                weak.SetTarget(again);
                return again;
            }

            if (_transitions.Count >= _pruneAt)
            {
                foreach (var dead in _transitions.Where(t => !t.Value.TryGetTarget(out _)).Select(t => t.Key).ToList())
                {
                    _transitions.Remove(dead);
                }

                _pruneAt = Math.Max(MinPruneAt, _transitions.Count * 2);
            }

            var next = new Shape(this, key, Cacheable);
            _transitions[key] = new WeakReference<Shape>(next);
            return next;
        }
    }

    /// <summary>The number of transitions this shape holds (live or not yet pruned).</summary>
    public int TransitionCount
    {
        get
        {
            lock (this)
            {
                return _transitions?.Count ?? 0;
            }
        }
    }

    /// <summary>Invalidates the inline cache entries of prototype hits.</summary>
    public static void Invalidate() => Interlocked.Increment(ref Epoch);
}

/// <summary>
/// An ordinary object: its named properties in a slot array described by a <see cref="Shape"/> (#1419), or in a dictionary
/// once it has more than <see cref="Shape.MaxProperties"/> of them or lost one that was not its last (dictionary mode, which
/// no inline cache hits); the symbol-keyed properties in a dictionary made on first use, the prototype and the extensible flag.
/// </summary>
internal class JsObject
{
    private Shape? _shape;
    private PropertySlot[] _slots;
    private OrderedDictionary<string, PropertySlot>? _dictionary;
    private OrderedDictionary<JsSymbol, PropertySlot>? _symbols;
    private JsObject? _prototype;

    public JsObject(JsObject? prototype)
    {
        _shape = IsExoticStorage ? Shape.ExoticRoot : Shape.Root;
        _slots = [];
        Prototype = prototype;
    }

    /// <summary>The object's own properties are not only its slots (an override of GetOwn): its shapes are never cached.</summary>
    protected virtual bool IsExoticStorage => false;

    /// <summary>The shape, or null in dictionary mode.</summary>
    public Shape? Shape => _shape;

    /// <summary>The slot at an index of the shape (the inline caches' read).</summary>
    public PropertySlot SlotAt(int index) => _slots[index];

    /// <summary>The number of named (string-keyed) own properties in the storage.</summary>
    public int NamedCount => _shape?.Count ?? _dictionary!.Count;

    /// <summary>The symbol-keyed own properties: after every string key in OrdinaryOwnPropertyKeys, in insertion order.</summary>
    public OrderedDictionary<JsSymbol, PropertySlot> SymbolProperties => _symbols ??= new();

    /// <summary>[[Prototype]]: setting it on an object that is itself a prototype invalidates the prototype hits of the inline caches.</summary>
    public JsObject? Prototype
    {
        get => _prototype;
        set
        {
            if (IsPrototype)
            {
                Shape.Invalidate();
            }

            if (value is not null)
            {
                value.IsPrototype = true;
            }

            _prototype = value;
        }
    }

    /// <summary>The object is (or was) the prototype of some object: its structural changes raise <see cref="Shape.Epoch"/>.</summary>
    public bool IsPrototype;

    public bool Extensible = true;

    public virtual string ClassName => "Object";

    /// <summary>An error object's [[ErrorData]], a boxed primitive's value.</summary>
    public object? Internal;

    /// <summary>[[PrivateElements]]: the private fields, methods and accessors of the classes that initialized this object.</summary>
    public Dictionary<PrivateName, PrivateElement>? PrivateElements;

    public virtual PropertySlot? GetOwn(string key) => GetStored(key);

    /// <summary>The own property in the storage (slots or dictionary), without the exotic overrides.</summary>
    protected PropertySlot? GetStored(string key)
    {
        if (_shape is { } shape)
        {
            var index = shape.IndexOf(key);
            return index >= 0 ? _slots[index] : null;
        }

        return _dictionary!.TryGetValue(key, out var slot) ? slot : null;
    }

    /// <summary>The string keys of the storage in creation order.</summary>
    protected IEnumerable<string> StoredKeys => _shape is { } shape ? shape.Keys : _dictionary!.Keys;

    /// <summary>Puts a slot into the storage: in place for an existing key, else a shape transition (or the dictionary).</summary>
    protected void Store(string key, PropertySlot slot)
    {
        if (_shape is not { } shape)
        {
            if (IsPrototype && (!_dictionary!.TryGetValue(key, out var old) || old.Flags != slot.Flags))
            {
                Shape.Invalidate();
            }

            _dictionary![key] = slot;
            return;
        }

        var index = shape.IndexOf(key);
        if (index >= 0)
        {
            // A prototype's property that changes its kind or attributes can change what a set through it does.
            if (IsPrototype && _slots[index].Flags != slot.Flags)
            {
                Shape.Invalidate();
            }

            _slots[index] = slot;
            return;
        }

        if (shape.Count >= Shape.MaxProperties)
        {
            ToDictionary();
            _dictionary![key] = slot;
            return;
        }

        AddSlot(shape.Add(key), slot);
    }

    /// <summary>Adds a slot for the key the transition to <paramref name="next"/> adds (the store of an inline cache's add entry).</summary>
    public void AddSlot(Shape next, PropertySlot slot)
    {
        var count = next.Count;
        if (_slots.Length < count)
        {
            Array.Resize(ref _slots, Math.Max(4, _slots.Length * 2));
        }

        _slots[count - 1] = slot;
        _shape = next;
        if (IsPrototype)
        {
            Shape.Invalidate();
        }
    }

    /// <summary>Removes a key from the storage: the last key goes back to the parent shape, any other means dictionary mode.</summary>
    protected void Unstore(string key)
    {
        if (IsPrototype)
        {
            Shape.Invalidate();
        }

        if (_shape is { } shape)
        {
            if (shape.Key is { } last && string.Equals(last, key, StringComparison.Ordinal))
            {
                _slots[shape.Count - 1] = null!;
                _shape = shape.Parent;
                return;
            }

            if (shape.IndexOf(key) < 0)
            {
                return;
            }

            ToDictionary();
        }

        _dictionary!.Remove(key);
    }

    /// <summary>Dictionary mode: the named properties move from the slots into a dictionary, for good.</summary>
    public void ToDictionary()
    {
        if (_shape is not { } shape)
        {
            return;
        }

        var keys = shape.Keys;
        var dictionary = new OrderedDictionary<string, PropertySlot>(Math.Max(keys.Length, 8), StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
        {
            dictionary.Add(keys[i], _slots[i]);
        }

        _dictionary = dictionary;
        _slots = [];
        _shape = null;
        if (IsPrototype)
        {
            Shape.Invalidate();
        }
    }

    public virtual IEnumerable<string> OwnKeys()
    {
        var keys = StoredKeys.ToList();
        if (!keys.Exists(IsIndex))
        {
            return keys;
        }

        var indices = keys.Where(IsIndex).OrderBy(k => uint.Parse(k, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        return indices.Concat(keys.Where(k => !IsIndex(k)));
    }

    public static bool IsIndex(string key) =>
        key.Length > 0 && key.Length <= 10 && char.IsAsciiDigit(key[0]) && (key == "0" || key[0] != '0') && key.All(char.IsAsciiDigit)
        && uint.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var index) && index != uint.MaxValue;

    /// <summary>[[DefineOwnProperty]] of an ordinary object, without the validation (callers check).</summary>
    public virtual void DefineOwn(string key, PropertySlot slot) => Store(key, slot);

    public virtual bool DeleteOwn(string key)
    {
        if (GetOwn(key) is not { } slot)
        {
            return true;
        }

        if ((slot.Flags & PropertyFlags.Configurable) == 0)
        {
            return false;
        }

        Unstore(key);
        return true;
    }

    /// <summary>[[GetOwnProperty]] for a string or symbol key.</summary>
    public virtual PropertySlot? GetOwnKey(object key) => OrdinaryGetOwnKey(key);

    /// <summary>The ordinary [[GetOwnProperty]], not virtual: the fast paths of Operations call it once they know the object is no proxy.</summary>
    public PropertySlot? OrdinaryGetOwnKey(object key) =>
        key is JsSymbol symbol ? _symbols is not null && _symbols.TryGetValue(symbol, out var slot) ? slot : null : GetOwn((string)key);

    /// <summary>Puts a slot in place without validation (callers check); a proxy turns it into [[DefineOwnProperty]].</summary>
    public virtual void DefineOwnKey(object key, PropertySlot slot)
    {
        if (key is JsSymbol symbol)
        {
            SymbolProperties[symbol] = slot;
        }
        else
        {
            DefineOwn((string)key, slot);
        }
    }

    public virtual bool DeleteOwnKey(object key)
    {
        if (key is not JsSymbol symbol)
        {
            return DeleteOwn((string)key);
        }

        if (_symbols is null || !_symbols.TryGetValue(symbol, out var slot))
        {
            return true;
        }

        if ((slot.Flags & PropertyFlags.Configurable) == 0)
        {
            return false;
        }

        SymbolProperties.Remove(symbol);
        return true;
    }

    /// <summary>[[OwnPropertyKeys]]; ordinary: integer indices ascending, strings in creation order, then symbols in creation order.</summary>
    public virtual List<object> OwnPropertyKeys() => _symbols is null ? [.. OwnKeys()] : [.. OwnKeys(), .. _symbols.Keys];

    // ----- The internal methods (ECMA-262 10.1): ordinary here, a proxy (JsProxy.cs) overrides them. Built-ins call these, never
    // the fields, where a proxy could be the object; the property access of compiled code keeps its fast path for ordinary objects
    // in Operations and hands over to these at the first proxy on the prototype chain. -----

    /// <summary>True for a proxy: the fast paths of Operations hand over to the internal methods at such an object.</summary>
    public bool IsProxy { get; protected init; }

    /// <summary>An immutable prototype exotic object (Object.prototype): [[SetPrototypeOf]] fails for any other prototype.</summary>
    public bool ImmutablePrototype;

    /// <summary>[[GetPrototypeOf]].</summary>
    public virtual JsObject? GetPrototypeOf() => Prototype;

    /// <summary>[[SetPrototypeOf]] (OrdinarySetPrototypeOf): false when not extensible or when it would make a cycle.</summary>
    public virtual bool SetPrototypeOf(JsObject? prototype)
    {
        if (ReferenceEquals(prototype, Prototype))
        {
            return true;
        }

        if (!Extensible || ImmutablePrototype)
        {
            return false;
        }

        for (var p = prototype; p is not null && !p.IsProxy; p = p.Prototype)
        {
            if (ReferenceEquals(p, this))
            {
                return false;
            }
        }

        Prototype = prototype;
        return true;
    }

    /// <summary>[[IsExtensible]].</summary>
    public virtual bool IsExtensible() => Extensible;

    /// <summary>[[PreventExtensions]].</summary>
    public virtual bool PreventExtensions()
    {
        Extensible = false;
        return true;
    }

    /// <summary>[[GetOwnProperty]].</summary>
    public PropertySlot? GetOwnProperty(object key) => GetOwnKey(key);

    /// <summary>[[DefineOwnProperty]] (OrdinaryDefineOwnProperty: ValidateAndApplyPropertyDescriptor).</summary>
    public virtual bool DefineOwnProperty(object key, PropertyDescriptor descriptor) =>
        PropertyDescriptor.ValidateAndApply(this, key, Extensible, descriptor, GetOwnKey(key));

    /// <summary>[[HasProperty]].</summary>
    public virtual bool HasProperty(object key) => Operations.HasProperty(this, key);

    /// <summary>[[Get]] with a receiver.</summary>
    public virtual object Get(object key, object receiver) => Operations.GetFrom(this, key, receiver);

    /// <summary>[[Set]] with a receiver (OrdinarySet).</summary>
    public virtual bool Set(object key, object value, object receiver)
    {
        if (ReferenceEquals(receiver, this))
        {
            return Operations.TrySet(this, key, value);
        }

        var own = GetOwnKey(key);
        if (own is null)
        {
            if (Prototype is { } parent)
            {
                return parent.Set(key, value, receiver);
            }

            own = new PropertySlot(Undefined.Value, PropertyFlags.All);
        }

        return Operations.SetWithOwnDescriptor(own, key, value, receiver);
    }

    /// <summary>[[Delete]].</summary>
    public virtual bool Delete(object key) => DeleteOwnKey(key);

    public void SetHidden(string key, object value) => DefineOwn(key, new PropertySlot(value, PropertyFlags.Writable | PropertyFlags.Configurable));
}

/// <summary>An array: dense elements in a list; holes are <c>null</c> entries of <see cref="Hole"/>.</summary>
internal sealed class JsArray(JsObject? prototype) : JsObject(prototype)
{
    protected override bool IsExoticStorage => true;

    public readonly List<object> Items = [];
    public bool LengthWritable = true;

    public override string ClassName => "Array";

    public override PropertySlot? GetOwn(string key)
    {
        if (key == "length")
        {
            return new PropertySlot((double)Items.Count, LengthWritable ? PropertyFlags.Writable : PropertyFlags.None);
        }

        if (IsIndex(key) && GetStored(key) is null)
        {
            var index = uint.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            return index < Items.Count && Items[(int)index] is not Hole ? new PropertySlot(Items[(int)index], PropertyFlags.All) : null;
        }

        return base.GetOwn(key);
    }

    public override IEnumerable<string> OwnKeys()
    {
        var indices = new List<string>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i] is not Hole)
            {
                indices.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return indices.Concat(base.OwnKeys().Where(k => !indices.Contains(k))).Append("length");
    }

    public override void DefineOwn(string key, PropertySlot slot)
    {
        if (key == "length")
        {
            SetLength(Operations.ToUint32Length(slot.Value));
            LengthWritable = (slot.Flags & PropertyFlags.Writable) != 0;
            return;
        }

        if (IsIndex(key))
        {
            var index = uint.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            if (slot.Flags == PropertyFlags.All && index < Items.Count + 100_000 && GetStored(key) is null)
            {
                while (Items.Count <= index)
                {
                    Items.Add(Hole.Value);
                }

                Items[(int)index] = slot.Value;
                return;
            }

            if (index >= Items.Count)
            {
                SetLength(index + 1);
            }

            if (index < Items.Count)
            {
                Items[(int)index] = Hole.Value;
            }
        }

        base.DefineOwn(key, slot);
    }

    public override bool DeleteOwn(string key)
    {
        if (key == "length")
        {
            return false;
        }

        if (IsIndex(key) && GetStored(key) is null)
        {
            var index = uint.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            if (index < Items.Count)
            {
                Items[(int)index] = Hole.Value;
            }

            return true;
        }

        return base.DeleteOwn(key);
    }

    public void SetLength(uint length)
    {
        if (length > 10_000_000)
        {
            throw new JsThrow(Operations.CurrentRealm!.MakeError("RangeError", "Invalid array length"));
        }

        if (length < Items.Count)
        {
            Items.RemoveRange((int)length, Items.Count - (int)length);
        }
        else
        {
            // The elements' references (the list's growth is counted by the thread's allocations as well).
            Operations.CurrentRealm?.ChargeAllocation(8L * (length - Items.Count));
        }

        while (Items.Count < length)
        {
            Items.Add(Hole.Value);
        }
    }
}

/// <summary>
/// A String object (a string wrapped by ToObject or made by <c>new String</c>): its characters are own enumerable, read-only
/// index properties and its <c>length</c> an own read-only property, as String exotic objects have them.
/// </summary>
internal sealed class JsStringObject : JsObject
{
    protected override bool IsExoticStorage => true;

    public JsStringObject(JsObject? prototype, string value) : base(prototype)
    {
        Internal = value;
        Value = value;
    }

    public string Value { get; }

    public override string ClassName => "String";

    private bool IsOwnIndex(string key, out int index)
    {
        index = 0;
        return IsIndex(key) && uint.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var i) && i < Value.Length
            && (index = (int)i) == i;
    }

    public override PropertySlot? GetOwn(string key)
    {
        if (key == "length")
        {
            return new PropertySlot((double)Value.Length, PropertyFlags.None);
        }

        return IsOwnIndex(key, out var index) ? new PropertySlot(Value[index].ToString(), PropertyFlags.Enumerable) : base.GetOwn(key);
    }

    public override IEnumerable<string> OwnKeys()
    {
        var indices = Enumerable.Range(0, Value.Length).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var own = base.OwnKeys().ToList();
        return indices.Concat(own.Where(IsIndex)).Append("length").Concat(own.Where(k => !IsIndex(k)));
    }

    public override void DefineOwn(string key, PropertySlot slot)
    {
        // The characters and the length cannot change: [[DefineOwnProperty]] validates against GetOwn first.
        if (key != "length" && !IsOwnIndex(key, out _))
        {
            base.DefineOwn(key, slot);
        }
    }

    public override bool DeleteOwn(string key) => key != "length" && !IsOwnIndex(key, out _) && base.DeleteOwn(key);
}

/// <summary>
/// An error object ([[ErrorData]]) with V8's own stack text, which Error.prototype's <c>stack</c> accessor returns (the error
/// has no own <c>stack</c> property). As in V8, its text is made when it is first read, so a subclass's constructor can still
/// set <c>name</c> and <c>message</c> after <c>super(...)</c>. The first line is the error's name and message; the frames
/// follow, taken when the error is made (Realm.Frames.cs; one anonymous frame when no script code runs).
/// </summary>
internal sealed class JsError : JsObject
{
    private string? _stack;

    public JsError(JsObject? prototype) : base(prototype)
    {
        Internal = "Error";
        var stack = Operations.CurrentRealm?.CaptureStack();
        Frames = stack?.Frames ?? Realm.AnonymousFrame;
        Location = stack is { Url: { } url } s ? (url, s.Line, s.Column) : null;
    }

    /// <summary>The frames of its stack as V8 writes them, each line "\n    at ...".</summary>
    public string Frames { get; }

    /// <summary>Where the error was made (<see cref="Realm.CaptureStack"/>): the innermost frame of a script; null without one.</summary>
    public (string Url, int Line, int Column)? Location { get; }

    /// <summary>The stack text, made on the first read and the same on every later one.</summary>
    public string Stack => _stack ??= StackText();

    /// <summary>The stack text of an error whose name and message are known when it is made (the realm's own errors).</summary>
    public void SetStack(string text) => _stack = text;

    private string StackText()
    {
        try
        {
            var name = Operations.Get(this, "name") is var n && n is Undefined ? "Error" : Operations.ToString(n);
            var message = Operations.Get(this, "message") is var m && m is Undefined ? string.Empty : Operations.ToString(m);
            return (name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message) + Frames;
        }
        catch (JsThrow)
        {
            return "Error" + Frames;
        }
    }
}

/// <summary>A function object: native or compiled script code.</summary>
internal abstract class JsFunction(JsObject? prototype) : JsObject(prototype)
{
    public override string ClassName => "Function";

    public virtual bool IsConstructor => true;

    /// <summary>[[Call]].</summary>
    public abstract object Call(object thisValue, object[] arguments);

    /// <summary>[[Call]] of an accessor's getter: no arguments. A binding's getter answers directly (#1622).</summary>
    public virtual object CallGetter(object thisValue) => Call(thisValue, []);

    /// <summary>[[Call]] of an accessor's setter with the value; a binding's setter takes it without an argument array (#1622).</summary>
    public virtual void CallSetter(object thisValue, object value) => Call(thisValue, [value]);

    /// <summary>[[Construct]]: <paramref name="newTarget"/> gives the prototype of the new object.</summary>
    public virtual object Construct(object[] arguments, JsFunction newTarget)
    {
        var prototype = Operations.Get(newTarget, "prototype") as JsObject ?? Operations.CurrentRealm!.ObjectPrototype;
        var instance = new JsObject(prototype);
        var result = Call(instance, arguments);
        return result is JsObject ? result : instance;
    }
}

internal class NativeFunction : JsFunction
{
    private readonly Func<object, object[], object> _code;
    private readonly Func<object[], JsFunction, object>? _construct;

    public NativeFunction(Realm realm, string name, int length, Func<object, object[], object> code, Func<object[], JsFunction, object>? construct = null)
        : base(realm.FunctionPrototype)
    {
        _code = code;
        _construct = construct;
        DefineOwn("length", (uint)length < (uint)LengthSlots.Length ? LengthSlots[length] : new PropertySlot((double)length, PropertyFlags.Configurable));
        DefineOwn("name", NameSlot(name));
    }

    /// <summary>A native function that is no constructor and overrides <see cref="Call"/> itself (the DOM bindings' members, #1622).</summary>
    protected NativeFunction(Realm realm, string name, int length)
        : this(realm, name, length, static (_, _) => throw new InvalidOperationException("The subclass calls."))
    {
    }

    // The length and name of the native functions (#1623): not writable, so no code changes their slots in place (a redefinition
    // puts a new slot, PropertyDescriptor.ValidateAndApply), and every native function shares them instead of making its own two.
    private static readonly PropertySlot[] LengthSlots = [.. Enumerable.Range(0, 8).Select(l => new PropertySlot((double)l, PropertyFlags.Configurable))];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PropertySlot> NameSlots = new(StringComparer.Ordinal);

    // The names of the bindings and built-ins are a fixed set; past the bound (names made at run time), a slot of its own.
    private const int NameSlotLimit = 16384;

    private static PropertySlot NameSlot(string name) =>
        NameSlots.TryGetValue(name, out var slot) ? slot
        : NameSlots.Count < NameSlotLimit ? NameSlots.GetOrAdd(name, static n => new PropertySlot(n, PropertyFlags.Configurable))
        : new PropertySlot(name, PropertyFlags.Configurable);

    public override bool IsConstructor => _construct is not null;

    public override object Call(object thisValue, object[] arguments) => _code(thisValue, arguments);

    public override object Construct(object[] arguments, JsFunction newTarget) =>
        _construct is { } construct ? construct(arguments, newTarget) : throw Operations.TypeError("not a constructor");
}

/// <summary>A function made by <c>Function.prototype.bind</c>.</summary>
internal sealed class BoundFunction : JsFunction
{
    private readonly JsFunction _target;
    private readonly object _boundThis;
    private readonly object[] _boundArguments;

    public JsFunction Target => _target;

    public BoundFunction(JsFunction target, object boundThis, object[] boundArguments) : base(target.GetPrototypeOf())
    {
        _target = target;
        _boundThis = boundThis;
        _boundArguments = boundArguments;
        var length = Operations.Get(target, "length") is double l ? Math.Max(0, l - boundArguments.Length) : 0;
        DefineOwn("length", new PropertySlot(length, PropertyFlags.Configurable));
        DefineOwn("name", new PropertySlot("bound " + (Operations.Get(target, "name") as string ?? string.Empty), PropertyFlags.Configurable));
    }

    public override bool IsConstructor => _target.IsConstructor;

    public override object Call(object thisValue, object[] arguments) => _target.Call(_boundThis, [.. _boundArguments, .. arguments]);

    public override object Construct(object[] arguments, JsFunction newTarget) =>
        _target.Construct([.. _boundArguments, .. arguments], newTarget == this ? _target : newTarget);
}

/// <summary>A runtime scope: the slots of the variables a function, block or loop iteration declares.</summary>
internal sealed class Env(Env? parent, int size)
{
    public Env(Env? parent, int size, CompileScope? scope) : this(parent, size) => Scope = scope;

    public readonly Env? Parent = parent;
    public readonly object[] Slots = new object[size];

    /// <summary>The compile-time scope of the slots: their names, for eval code and the dynamic mode, which resolve names at run time.</summary>
    public CompileScope? Scope;

    /// <summary>The object of a <c>with</c> statement's environment.</summary>
    public JsObject? With;

    /// <summary>The vars a sloppy direct eval declared in this function's (var-scope) environment.</summary>
    public Dictionary<string, object>? Extra;
}

/// <summary>A JavaScript <c>throw</c>: the thrown value travels as a .NET exception.</summary>
internal sealed class JsThrow(object value) : Exception("Uncaught JavaScript exception")
{
    public object Value { get; } = value;
}

/// <summary>A hit limit (time, statements): no script <c>catch</c> or <c>finally</c> can stop it from unwinding.</summary>
internal sealed class ScriptLimitException(string message) : Exception(message);

/// <summary>
/// A string that concatenates lazily (#1419): the result of <c>s += x</c> on a local variable holds a builder that later
/// appends extend in place while this rope is its newest one, and is flattened to a <see cref="string"/> on first read. A rope
/// lives only in a variable's slot: every read of a variable flattens (<see cref="Runtime.Flat"/>), so no other code
/// (operators, built-ins, the host) ever sees one.
/// </summary>
internal sealed class JsRope
{
    /// <summary>Shorter results stay plain strings.</summary>
    public const int MinLength = 256;

    private readonly System.Text.StringBuilder _builder;
    private readonly int _length;
    private string? _flat;

    public JsRope(string left, string right)
    {
        _builder = new System.Text.StringBuilder(left, Math.Max(MinLength * 2, (left.Length + right.Length) * 2));
        _builder.Append(right);
        _length = _builder.Length;
    }

    private JsRope(System.Text.StringBuilder builder)
    {
        _builder = builder;
        _length = builder.Length;
    }

    public int Length => _length;

    /// <summary>This rope followed by <paramref name="right"/>: the builder grows in place unless a later rope already extended it.</summary>
    public JsRope Append(string right)
    {
        if (_builder.Length == _length)
        {
            _builder.Append(right);
            return new JsRope(_builder);
        }

        return new JsRope(ToString(), right);
    }

    /// <summary>The flat string, made once: a long one is charged to the realm's memory budget before it is made.</summary>
    public override string ToString()
    {
        if (_flat is null)
        {
            Operations.CurrentRealm?.ChargeAllocation(2L * _length);
            _flat = _builder.ToString(0, _length);
        }

        return _flat;
    }
}
