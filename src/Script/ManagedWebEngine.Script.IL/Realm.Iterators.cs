using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Symbol, the iterator prototypes and the built-ins that take iterables (#1406).</summary>
internal sealed partial class Realm
{
    private readonly Dictionary<string, JsSymbol> _symbolRegistry = new(StringComparer.Ordinal);

    public JsObject SymbolPrototype { get; private set; } = null!;

    /// <summary>%IteratorPrototype%.</summary>
    public JsObject IteratorPrototype { get; private set; } = null!;

    public JsObject ArrayIteratorPrototype { get; private set; } = null!;

    public JsObject StringIteratorPrototype { get; private set; } = null!;

    /// <summary>%Array.prototype.values%, also the arguments object's @@iterator.</summary>
    public JsFunction ArrayValues { get; private set; } = null!;

    private NativeFunction SymbolMethod(JsObject target, JsSymbol key, string name, int length, Func<object, object[], object> code,
        PropertyFlags flags = PropertyFlags.Writable | PropertyFlags.Configurable)
    {
        var function = new NativeFunction(this, name, length, code);
        target.DefineOwnKey(key, new PropertySlot(function, flags));
        return function;
    }

    private void Getter(JsObject target, object key, string name, Func<object, object> code)
    {
        var function = new NativeFunction(this, "get " + name, 0, (t, _) => code(t));
        target.DefineOwnKey(key, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = function });
    }

    private void SetUpSymbol()
    {
        var p = SymbolPrototype = new JsObject(ObjectPrototype);
        var ctor = Constructor("Symbol", 0, p,
            (_, a) => new JsSymbol(A(a, 0) is Undefined ? Undefined.Value : Operations.ToString(A(a, 0))),
            (_, _) => throw TypeError("Symbol is not a constructor"));
        foreach (var symbol in JsSymbol.WellKnown)
        {
            ctor.DefineOwn(((string)symbol.Description)["Symbol.".Length..], new PropertySlot(symbol, PropertyFlags.None));
        }

        Method(ctor, "for", 1, (_, a) =>
        {
            var key = Operations.ToString(A(a, 0));
            if (!_symbolRegistry.TryGetValue(key, out var symbol))
            {
                symbol = new JsSymbol(key);
                _symbolRegistry[key] = symbol;
            }

            return symbol;
        });
        Method(ctor, "keyFor", 1, (_, a) =>
        {
            if (A(a, 0) is not JsSymbol symbol)
            {
                throw TypeError($"{ToDisplay(A(a, 0))} is not a symbol");
            }

            return symbol.Description is string key && _symbolRegistry.TryGetValue(key, out var registered) && ReferenceEquals(registered, symbol)
                ? key
                : Undefined.Value;
        });
        JsSymbol ThisSymbol(object t) => t switch
        {
            JsSymbol s => s,
            JsObject { Internal: JsSymbol s } => s,
            _ => throw TypeError("Symbol.prototype.valueOf requires that 'this' be a Symbol"),
        };
        Method(p, "toString", 0, (t, _) => ThisSymbol(t).ToString());
        Method(p, "valueOf", 0, (t, _) => ThisSymbol(t));
        Getter(p, "description", "description", t => ThisSymbol(t).Description);
        SymbolMethod(p, JsSymbol.ToPrimitive, "[Symbol.toPrimitive]", 1, (t, _) => ThisSymbol(t), PropertyFlags.Configurable);
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Symbol", PropertyFlags.Configurable));

        // Function.prototype[@@hasInstance] and the iterator-taking parts of Object.
        SymbolMethod(FunctionPrototype, JsSymbol.HasInstance, "[Symbol.hasInstance]", 1, (t, a) => OrdinaryHasInstance(t, A(a, 0)), PropertyFlags.None);
        var objectCtor = (JsObject)Get(GlobalObject, "Object");
        Method(objectCtor, "getOwnPropertySymbols", 1, (_, a) => MakeArray(ToObject(A(a, 0)).OwnPropertyKeys().Where(k => k is JsSymbol)));
        Method(objectCtor, "fromEntries", 1, (_, a) =>
        {
            var iterable = RequireObjectCoercible(A(a, 0));
            var result = new JsObject(ObjectPrototype);
            var record = Iteration.GetIterator(iterable);
            while (Iteration.Step(record))
            {
                Tick();
                try
                {
                    if (record.Value is not JsObject entry)
                    {
                        throw TypeError($"Iterator value {ToDisplay(record.Value)} is not an entry object");
                    }

                    var key = Get(entry, "0");
                    var value = Get(entry, "1");
                    result.DefineOwnKey(ToPropertyKey(key), new PropertySlot(value, PropertyFlags.All));
                }
                catch (JsThrow)
                {
                    Iteration.CloseOnThrow(record);
                    throw;
                }
            }

            return result;
        });
        Method(objectCtor, "groupBy", 2, (_, a) =>
        {
            var items = RequireObjectCoercible(A(a, 0));
            var callback = A(a, 1) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 1))} is not a function");
            var groups = new List<(object Key, JsArray Items)>();
            var record = Iteration.GetIterator(items);
            var k = 0.0;
            while (Iteration.Step(record))
            {
                Tick();
                object key;
                try
                {
                    key = ToPropertyKey(callback.Call(Undefined.Value, [record.Value, k]));
                }
                catch (JsThrow)
                {
                    Iteration.CloseOnThrow(record);
                    throw;
                }

                var index = groups.FindIndex(g => Equals(g.Key, key));
                if (index < 0)
                {
                    groups.Add((key, new JsArray(ArrayPrototype)));
                    index = groups.Count - 1;
                }

                groups[index].Items.Items.Add(record.Value);
                k++;
            }

            var result = new JsObject(null);
            foreach (var (key, list) in groups)
            {
                result.DefineOwnKey(key, new PropertySlot(list, PropertyFlags.All));
            }

            return result;
        });
    }

    private void SetUpIterators()
    {
        var iteratorPrototype = IteratorPrototype = new JsObject(ObjectPrototype);
        SymbolMethod(iteratorPrototype, JsSymbol.Iterator, "[Symbol.iterator]", 0, (t, _) => t);

        var arrayIterator = ArrayIteratorPrototype = new JsObject(iteratorPrototype);
        Method(arrayIterator, "next", 0, (t, _) =>
        {
            if (t is not ArrayIterator iterator)
            {
                throw TypeError("next method called on an incompatible receiver " + ToDisplay(t));
            }

            if (iterator.Target is not { } target)
            {
                return IterResult(Undefined.Value, true);
            }

            var length = target is JsTypedArray typed
                ? typed.IsOutOfBounds ? throw TypeError("Cannot perform %ArrayIteratorPrototype%.next on a detached or out-of-bounds TypedArray") : typed.Length
                : LengthOf(target);
            if (iterator.Index >= length)
            {
                iterator.Target = null;
                return IterResult(Undefined.Value, true);
            }

            var index = iterator.Index++;
            return iterator.Kind switch
            {
                "keys" => IterResult(index, false),
                "values" => IterResult(Get(target, Index(index)), false),
                _ => IterResult(MakeArray([index, Get(target, Index(index))]), false),
            };
        });
        arrayIterator.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Array Iterator", PropertyFlags.Configurable));
        var p = ArrayPrototype;
        Method(p, "keys", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ToObject(t), "keys"));
        Method(p, "entries", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ToObject(t), "entries"));
        ArrayValues = Method(p, "values", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ToObject(t), "values"));
        p.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(ArrayValues, PropertyFlags.Writable | PropertyFlags.Configurable));

        var stringIterator = StringIteratorPrototype = new JsObject(iteratorPrototype);
        Method(stringIterator, "next", 0, (t, _) =>
        {
            if (t is not StringIterator iterator)
            {
                throw TypeError("next method called on an incompatible receiver " + ToDisplay(t));
            }

            if (iterator.Text is not { } text || iterator.Position >= text.Length)
            {
                iterator.Text = null;
                return IterResult(Undefined.Value, true);
            }

            var length = char.IsHighSurrogate(text[iterator.Position]) && iterator.Position + 1 < text.Length
                && char.IsLowSurrogate(text[iterator.Position + 1]) ? 2 : 1;
            var value = text.Substring(iterator.Position, length);
            iterator.Position += length;
            return IterResult(value, false);
        });
        stringIterator.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("String Iterator", PropertyFlags.Configurable));
        SymbolMethod(StringPrototype, JsSymbol.Iterator, "[Symbol.iterator]", 0, (t, _) =>
            new StringIterator(StringIteratorPrototype, ThisString(t, "[Symbol.iterator]")));

        var arrayCtor = (JsObject)Get(GlobalObject, "Array");
        Method(arrayCtor, "from", 1, (t, a) => ArrayFrom(t, A(a, 0), A(a, 1), A(a, 2)));
        Method(arrayCtor, "of", 0, (t, a) =>
        {
            var result = t is JsFunction { IsConstructor: true } c ? (JsObject)c.Construct([(double)a.Length], c) : MakeArray([]);
            for (var i = 0; i < a.Length; i++)
            {
                CreateDataPropertyOrThrow(result, Iteration.Index(i), a[i]);
            }

            Set(result, "length", (double)a.Length, true);
            return result;
        });
    }

    internal JsObject IterResult(object value, bool done)
    {
        var result = new JsObject(ObjectPrototype);
        result.DefineOwn("value", new PropertySlot(value, PropertyFlags.All));
        result.DefineOwn("done", new PropertySlot(done, PropertyFlags.All));
        return result;
    }

    private void CreateDataPropertyOrThrow(JsObject target, object key, object value)
    {
        var current = target.GetOwnKey(key);
        if (current is not null && (current.Flags & PropertyFlags.Configurable) == 0
            && !(current.Flags.HasFlag(PropertyFlags.Writable | PropertyFlags.Enumerable) && !current.IsAccessor))
        {
            throw TypeError($"Cannot redefine property: {ToDisplay(key)}");
        }

        if (current is null && !target.Extensible)
        {
            throw TypeError($"Cannot define property {ToDisplay(key)}, object is not extensible");
        }

        target.DefineOwnKey(key, new PropertySlot(value, PropertyFlags.All));
    }

    private object ArrayFrom(object constructor, object items, object mapFunction, object thisArg)
    {
        var mapper = mapFunction is Undefined ? null : mapFunction as JsFunction ?? throw TypeError($"{ToDisplay(mapFunction)} is not a function");
        var usingIterator = GetMethod(items, JsSymbol.Iterator);
        if (usingIterator is not null)
        {
            var result = constructor is JsFunction { IsConstructor: true } c ? (JsObject)ToObject(c.Construct([], c)) : MakeArray([]);
            var record = Iteration.GetIteratorFromMethod(items, usingIterator);
            var k = 0;
            while (Iteration.Step(record))
            {
                Tick();
                try
                {
                    var value = mapper is null ? record.Value : mapper.Call(thisArg, [record.Value, (double)k]);
                    CreateDataPropertyOrThrow(result, Iteration.Index(k), value);
                }
                catch (JsThrow)
                {
                    Iteration.CloseOnThrow(record);
                    throw;
                }

                k++;
            }

            Set(result, "length", (double)k, true);
            return result;
        }

        var arrayLike = ToObject(items);
        var length = LengthOf(arrayLike);
        var target = constructor is JsFunction { IsConstructor: true } ctor ? ToObject(ctor.Construct([length], ctor)) : MakeArray([]);
        for (var i = 0.0; i < length; i++)
        {
            Tick();
            var value = Get(arrayLike, Index(i));
            CreateDataPropertyOrThrow(target, Index(i), mapper is null ? value : mapper.Call(thisArg, [value, i]));
        }

        Set(target, "length", length, true);
        return target;
    }

    private void SetUpAggregateError()
    {
        var prototype = new JsObject(ErrorPrototype);
        ErrorPrototypes["AggregateError"] = prototype;
        prototype.SetHidden("name", "AggregateError");
        prototype.SetHidden("message", string.Empty);
        JsObject Make(JsObject proto, object[] a)
        {
            var error = new JsObject(proto) { Internal = "Error" };
            if (A(a, 1) is not Undefined)
            {
                error.SetHidden("message", Operations.ToString(A(a, 1)));
            }

            if (A(a, 2) is JsObject options && HasProperty(options, "cause"))
            {
                error.SetHidden("cause", Get(options, "cause"));
            }

            error.SetHidden("errors", MakeArray(Iteration.ToList(A(a, 0))));
            return error;
        }

        var ctor = Constructor("AggregateError", 2, prototype, (_, a) => Make(prototype, a), (a, nt) => Make(PrototypeFrom(nt, prototype), a));
        ctor.Prototype = (JsObject)Get(GlobalObject, "Error");
    }

    /// <summary>An Array Iterator: the target (null once done), the next index and the kind (keys, values, entries).</summary>
    private sealed class ArrayIterator(JsObject prototype, JsObject target, string kind) : JsObject(prototype)
    {
        public JsObject? Target = target;
        public double Index;

        public string Kind { get; } = kind;
    }

    /// <summary>A String Iterator: the text (null once done) and the position in UTF-16 code units.</summary>
    private sealed class StringIterator(JsObject prototype, string text) : JsObject(prototype)
    {
        public string? Text = text;
        public int Position;
    }
}
