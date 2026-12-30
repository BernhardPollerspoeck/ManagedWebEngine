namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The inline cache of one property site of compiled code (#1419): the compiler makes one per named <c>o.x</c> read, write
/// and method call and loads it as a constant. Each entry maps a receiver <see cref="Shape"/> to where the property is:
/// a slot of the receiver, a slot of an object on its prototype chain (valid while the receiver's prototype is the same
/// and <see cref="Shape.Epoch"/> has not moved), or, for a write, the transition that adds it. One entry is monomorphic,
/// up to <see cref="MaxEntries"/> polymorphic; a site that sees more shapes is megamorphic and does the plain lookup.
/// Objects in dictionary mode and exotic objects never hit. The compiled code is shared by the realms of an engine,
/// so the entries are replaced as a whole, never changed in place, and hold a realm's objects only weakly.
/// </summary>
internal sealed class PropertyCache(string key)
{
    public const int MaxEntries = 4;

    public readonly string Key = key;

    public Entry[] Entries = [];

    public bool Megamorphic;

    /// <summary>
    /// A cache entry. The objects it names (the receiver's prototype, the holder) are held weakly: the compiled code and so
    /// its caches outlive the realm (the engine shares compiled scripts across its realms), and a cache must not keep a
    /// closed realm's objects alive. An entry whose objects were collected simply never hits again.
    /// </summary>
    internal sealed class Entry(Shape shape, int index, JsObject? prototype, JsObject? holder, int epoch, Shape? next)
    {
        public readonly Shape Shape = shape;
        public readonly int Index = index;

        /// <summary>The receiver's prototype the entry was made with (prototype hits and adds); null for a null prototype.</summary>
        private readonly WeakReference<JsObject>? _prototype = prototype is null ? null : new(prototype);

        /// <summary>The object on the prototype chain that holds the property; null for an own property or an add.</summary>
        private readonly WeakReference<JsObject>? _holder = holder is null ? null : new(holder);

        public readonly int Epoch = epoch;

        /// <summary>For a write that adds the property: the shape after the add.</summary>
        public readonly Shape? Next = next;

        /// <summary>An own property (no holder on the chain).</summary>
        public bool IsOwn => _holder is null;

        /// <summary>The receiver's prototype is the one the entry was made with.</summary>
        public bool HasPrototype(JsObject? prototype) => prototype is null
            ? _prototype is null
            : _prototype is not null && _prototype.TryGetTarget(out var p) && ReferenceEquals(p, prototype);

        public bool TryGetHolder(out JsObject holder)
        {
            holder = null!;
            return _holder is not null && _holder.TryGetTarget(out holder!);
        }
    }

    private void Add(Entry entry)
    {
        // A stale entry of the same shape (an older epoch, a collected prototype) is replaced, and does not count.
        var kept = Entries.Where(e => !ReferenceEquals(e.Shape, entry.Shape)).ToList();
        if (kept.Count >= MaxEntries)
        {
            Megamorphic = true;
            Entries = [];
            return;
        }

        kept.Add(entry);
        Entries = [.. kept];
    }

    /// <summary>A read <c>o.key</c>.</summary>
    public object Get(object target)
    {
        if (target is JsObject o && o.Shape is { } shape)
        {
            foreach (var e in Entries)
            {
                if (!ReferenceEquals(e.Shape, shape))
                {
                    continue;
                }

                if (e.IsOwn)
                {
                    return Read(o.SlotAt(e.Index), target);
                }

                if (e.Epoch == Volatile.Read(ref Shape.Epoch) && e.HasPrototype(o.Prototype) && e.TryGetHolder(out var holder))
                {
                    return Read(holder.SlotAt(e.Index), target);
                }
            }

            if (!Megamorphic && shape.Cacheable)
            {
                return Miss(o, shape);
            }
        }

        return Operations.Get(target, Key);
    }

    private static object Read(PropertySlot slot, object receiver) =>
        !slot.IsAccessor ? slot.Value : slot.Getter is JsFunction getter ? getter.Call(receiver, []) : Undefined.Value;

    private object Miss(JsObject o, Shape shape)
    {
        var epoch = Volatile.Read(ref Shape.Epoch);
        var index = shape.IndexOf(Key);
        if (index >= 0)
        {
            Add(new Entry(shape, index, null, null, epoch, null));
            return Read(o.SlotAt(index), o);
        }

        for (var p = o.Prototype; p is not null; p = p.Prototype)
        {
            if (p.IsProxy || p.Shape is not { Cacheable: true } holderShape)
            {
                break;
            }

            index = holderShape.IndexOf(Key);
            if (index >= 0)
            {
                Add(new Entry(shape, index, o.Prototype, p, epoch, null));
                return Read(p.SlotAt(index), o);
            }
        }

        return Operations.GetFrom(o, Key, o);
    }

    /// <summary>A write <c>o.key = value</c>.</summary>
    public object Set(object target, object value, bool strict)
    {
        if (target is JsObject o && o.Shape is { } shape)
        {
            foreach (var e in Entries)
            {
                if (!ReferenceEquals(e.Shape, shape))
                {
                    continue;
                }

                if (e.Next is null)
                {
                    var slot = o.SlotAt(e.Index);
                    if ((slot.Flags & (PropertyFlags.Writable | PropertyFlags.Accessor)) == PropertyFlags.Writable)
                    {
                        slot.Value = value;
                        return value;
                    }

                    break;
                }

                if (o.Extensible && e.Epoch == Volatile.Read(ref Shape.Epoch) && e.HasPrototype(o.Prototype))
                {
                    o.AddSlot(e.Next, new PropertySlot(value, PropertyFlags.All));
                    return value;
                }
            }

            if (!Megamorphic && shape.Cacheable)
            {
                return SetMiss(o, shape, value, strict);
            }
        }

        return Operations.Set(target, Key, value, strict);
    }

    private object SetMiss(JsObject o, Shape shape, object value, bool strict)
    {
        var epoch = Volatile.Read(ref Shape.Epoch);
        var index = shape.IndexOf(Key);
        if (index >= 0)
        {
            var slot = o.SlotAt(index);
            if ((slot.Flags & (PropertyFlags.Writable | PropertyFlags.Accessor)) == PropertyFlags.Writable)
            {
                Add(new Entry(shape, index, null, null, epoch, null));
            }
        }
        else if (o.Extensible && shape.Count < Shape.MaxProperties && PlainChain(o.Prototype))
        {
            Operations.Set(o, Key, value, strict);
            if (o.Shape is { } after && after.Parent == shape && after.Key == Key)
            {
                Add(new Entry(shape, -1, o.Prototype, null, epoch, after));
            }

            return value;
        }

        return Operations.Set(o, Key, value, strict);
    }

    /// <summary>No object on the chain is exotic or has the key: a write adds an own data property.</summary>
    private bool PlainChain(JsObject? start)
    {
        for (var p = start; p is not null; p = p.Prototype)
        {
            if (p.IsProxy || p.Shape is not { Cacheable: true } s || s.IndexOf(Key) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A method call <c>o.key(...arguments)</c>.</summary>
    public object Call(object target, object[] arguments, string description)
    {
        if (target is null or Undefined)
        {
            throw Operations.TypeError($"Cannot read properties of {Operations.ToString(target)} (reading '{Key}')");
        }

        if (Get(target) is not JsFunction function)
        {
            throw Operations.TypeError($"{description} is not a function");
        }

        return function.Call(target, arguments);
    }

    /// <summary><see cref="Call"/> in tail position of strict code (#1587): a proper tail call where the method allows one.</summary>
    public object TailCall(object target, object[] arguments, string description)
    {
        if (target is null or Undefined)
        {
            throw Operations.TypeError($"Cannot read properties of {Operations.ToString(target)} (reading '{Key}')");
        }

        return Runtime.TailCall(Get(target), target, arguments, description);
    }
}
