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
    public static readonly JsSymbol AsyncIterator = new("Symbol.asyncIterator");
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
        [AsyncIterator, HasInstance, IsConcatSpreadable, Iterator, Match, MatchAll, Replace, Search, Species, Split, ToPrimitive, ToStringTag, Unscopables];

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
/// An object in dictionary mode: own properties in insertion order (integer keys are not reordered in the skeleton),
/// the prototype and the extensible flag. Shapes and inline caches replace the dictionary in a later ticket.
/// </summary>
internal class JsObject(JsObject? prototype)
{
    public readonly OrderedDictionary<string, PropertySlot> Properties = new(StringComparer.Ordinal);

    /// <summary>The symbol-keyed own properties: after every string key in OrdinaryOwnPropertyKeys, in insertion order.</summary>
    public readonly OrderedDictionary<JsSymbol, PropertySlot> SymbolProperties = new();
    public JsObject? Prototype = prototype;
    public bool Extensible = true;

    public virtual string ClassName => "Object";

    /// <summary>An error object's [[ErrorData]], a boxed primitive's value.</summary>
    public object? Internal;

    /// <summary>[[PrivateElements]]: the private fields, methods and accessors of the classes that initialized this object.</summary>
    public Dictionary<PrivateName, PrivateElement>? PrivateElements;

    public virtual PropertySlot? GetOwn(string key) => Properties.TryGetValue(key, out var slot) ? slot : null;

    public virtual IEnumerable<string> OwnKeys()
    {
        var keys = Properties.Keys.ToList();
        var indices = keys.Where(IsIndex).OrderBy(k => uint.Parse(k, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        return indices.Concat(keys.Where(k => !IsIndex(k)));
    }

    public static bool IsIndex(string key) =>
        key.Length > 0 && key.Length <= 10 && (key == "0" || key[0] != '0') && key.All(char.IsAsciiDigit)
        && uint.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var index) && index != uint.MaxValue;

    /// <summary>[[DefineOwnProperty]] of an ordinary object, without the validation (callers check).</summary>
    public virtual void DefineOwn(string key, PropertySlot slot) => Properties[key] = slot;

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

        Properties.Remove(key);
        return true;
    }

    /// <summary>[[GetOwnProperty]] for a string or symbol key.</summary>
    public virtual PropertySlot? GetOwnKey(object key) => OrdinaryGetOwnKey(key);

    /// <summary>The ordinary [[GetOwnProperty]], not virtual: the fast paths of Operations call it once they know the object is no proxy.</summary>
    public PropertySlot? OrdinaryGetOwnKey(object key) =>
        key is JsSymbol symbol ? SymbolProperties.TryGetValue(symbol, out var slot) ? slot : null : GetOwn((string)key);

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

        if (!SymbolProperties.TryGetValue(symbol, out var slot))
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
    public virtual List<object> OwnPropertyKeys() => [.. OwnKeys(), .. SymbolProperties.Keys];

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
    public readonly List<object> Items = [];
    public bool LengthWritable = true;

    public override string ClassName => "Array";

    public override PropertySlot? GetOwn(string key)
    {
        if (key == "length")
        {
            return new PropertySlot((double)Items.Count, LengthWritable ? PropertyFlags.Writable : PropertyFlags.None);
        }

        if (IsIndex(key) && !Properties.ContainsKey(key))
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
            if (slot.Flags == PropertyFlags.All && index < Items.Count + 100_000 && !Properties.ContainsKey(key))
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

        if (IsIndex(key) && !Properties.ContainsKey(key))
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
/// An error object ([[ErrorData]]) with V8's own <c>stack</c>: as in V8, its text is made when it is first read, so a
/// subclass's constructor can still set <c>name</c> and <c>message</c> after <c>super(...)</c>. The first line is the
/// error's name and message; the engine has no stack frames yet, so one anonymous frame follows.
/// </summary>
internal sealed class JsError : JsObject
{
    private static readonly object Pending = new();

    public JsError(JsObject? prototype) : base(prototype)
    {
        Internal = "Error";
        DefineOwn("stack", new PropertySlot(Pending, PropertyFlags.Writable | PropertyFlags.Configurable));
    }

    public override PropertySlot? GetOwn(string key)
    {
        var slot = base.GetOwn(key);
        if (slot is not null && ReferenceEquals(slot.Value, Pending))
        {
            slot.Value = string.Empty;
            slot.Value = StackText();
        }

        return slot;
    }

    private string StackText()
    {
        try
        {
            var name = Operations.Get(this, "name") is var n && n is Undefined ? "Error" : Operations.ToString(n);
            var message = Operations.Get(this, "message") is var m && m is Undefined ? string.Empty : Operations.ToString(m);
            return (name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message) + "\n    at <anonymous>";
        }
        catch (JsThrow)
        {
            return "Error\n    at <anonymous>";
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

    /// <summary>[[Construct]]: <paramref name="newTarget"/> gives the prototype of the new object.</summary>
    public virtual object Construct(object[] arguments, JsFunction newTarget)
    {
        var prototype = Operations.Get(newTarget, "prototype") as JsObject ?? Operations.CurrentRealm!.ObjectPrototype;
        var instance = new JsObject(prototype);
        var result = Call(instance, arguments);
        return result is JsObject ? result : instance;
    }
}

internal sealed class NativeFunction : JsFunction
{
    private readonly Func<object, object[], object> _code;
    private readonly Func<object[], JsFunction, object>? _construct;

    public NativeFunction(Realm realm, string name, int length, Func<object, object[], object> code, Func<object[], JsFunction, object>? construct = null)
        : base(realm.FunctionPrototype)
    {
        _code = code;
        _construct = construct;
        DefineOwn("length", new PropertySlot((double)length, PropertyFlags.Configurable));
        DefineOwn("name", new PropertySlot(name, PropertyFlags.Configurable));
    }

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
