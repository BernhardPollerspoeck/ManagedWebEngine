using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Array and Array.prototype (ECMAScript 2025, 23.1), without the iterator-based members.</summary>
internal sealed partial class Realm
{
    private const double MaxSafeInteger = 9007199254740991;

    private JsFunction Callable(object value) =>
        value as JsFunction ?? throw TypeError($"{Describe(value)} is not a function");

    private static string Describe(object value) => value switch
    {
        string s => "\"" + s + "\"",
        JsFunction => "function",
        JsArray => "array",
        JsObject => "#<Object>",
        _ => Operations.ToString(value),
    };

    /// <summary>CreateDataPropertyOrThrow.</summary>
    private static void CreateData(JsObject o, string key, object value)
    {
        if (o.IsProxy)
        {
            if (!o.DefineOwnProperty(key, PropertyDescriptor.Data(value, PropertyFlags.All)))
            {
                throw TypeError($"'defineProperty' on proxy: trap returned falsish for property '{key}'");
            }

            return;
        }

        if (o.GetOwn(key) is { } slot && (slot.Flags & PropertyFlags.Configurable) == 0
            && (slot.IsAccessor || (slot.Flags & (PropertyFlags.Writable | PropertyFlags.Enumerable)) != (PropertyFlags.Writable | PropertyFlags.Enumerable)))
        {
            throw TypeError($"Cannot redefine property: {key}");
        }

        if (o.GetOwn(key) is null && !o.Extensible)
        {
            throw TypeError($"Cannot add property {key}, object is not extensible");
        }

        o.DefineOwn(key, new PropertySlot(value, PropertyFlags.All));
    }

    private static void SetOrThrow(JsObject o, string key, object value) => Set(o, key, value, true);

    private static void DeleteOrThrow(JsObject o, string key) => Delete(o, key, true);

    private JsArray NewArrayOfLength(double length)
    {
        if (length > uint.MaxValue)
        {
            throw new JsThrow(MakeError("RangeError", "Invalid array length"));
        }

        var array = new JsArray(ArrayPrototype);
        array.SetLength((uint)length);
        return array;
    }

    private void SetUpArray()
    {
        var p = ArrayPrototype;
        var ctor = _arrayConstructor = Constructor("Array", 1, p, (_, a) => NewArray(a, ArrayPrototype), (a, nt) => NewArray(a, PrototypeFrom(nt, ArrayPrototype)));
        Getter(ctor, JsSymbol.Species, "[Symbol.species]", t => t);
        _arraySpeciesGetter = ctor.GetOwnKey(JsSymbol.Species)!.Getter;
        var unscopables = new JsObject(null);
        foreach (var name in (string[])["at", "copyWithin", "entries", "fill", "find", "findIndex", "findLast", "findLastIndex", "flat", "flatMap", "includes", "keys", "toReversed", "toSorted", "toSpliced", "values"])
        {
            unscopables.DefineOwn(name, new PropertySlot(true, PropertyFlags.All));
        }

        p.DefineOwnKey(JsSymbol.Unscopables, new PropertySlot(unscopables, PropertyFlags.Configurable));
        Method(ctor, "isArray", 1, (_, a) => IsArray(A(a, 0)));
        Method(ctor, "of", 0, (t, a) =>
        {
            var result = t is JsFunction { IsConstructor: true } c && !ReferenceEquals(c, ctor) ? (JsObject)c.Construct([(double)a.Length], c) : new JsArray(ArrayPrototype);
            for (var i = 0; i < a.Length; i++)
            {
                CreateData(result, Index(i), a[i]);
            }

            SetOrThrow(result, "length", (double)a.Length);
            return result;
        });
        Method(ctor, "from", 1, (t, a) =>
        {
            var mapper = A(a, 1) is Undefined ? null : Callable(A(a, 1));
            var source = A(a, 0);
            var items = source is string s ? CodePoints(s).Cast<object>().ToList() : null;
            var arrayLike = items is null ? ToObject(source) : null;
            var length = items?.Count ?? LengthOf(arrayLike!);
            var result = t is JsFunction { IsConstructor: true } c && !ReferenceEquals(c, ctor) ? (JsObject)c.Construct([length], c) : new JsArray(ArrayPrototype);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var value = items is not null ? items[(int)i] : Get(arrayLike!, Index(i));
                CreateData(result, Index(i), mapper is null ? value : mapper.Call(A(a, 2), [value, i]));
            }

            SetOrThrow(result, "length", length);
            return result;
        });

        Method(p, "at", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var relative = ToIntegerOrInfinity(A(a, 0));
            var k = relative >= 0 ? relative : length + relative;
            return k < 0 || k >= length ? Undefined.Value : Get(o, Index(k));
        });
        Method(p, "push", 1, (t, a) =>
        {
            var o = ToObject(t);
            if (o is JsArray array && array.LengthWritable && array.Extensible && array.NamedCount == 0)
            {
                array.Items.AddRange(a);
                return Num(array.Items.Count);
            }

            var length = LengthOf(o);
            if (length + a.Length > MaxSafeInteger)
            {
                throw TypeError("Pushing " + a.Length + " elements on an array-like of length " + NumberToString(length) + " is disallowed, as the total surpasses 2**53-1");
            }

            foreach (var item in a)
            {
                SetOrThrow(o, Index(length++), item);
            }

            SetOrThrow(o, "length", length);
            return length;
        });
        Method(p, "pop", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                SetOrThrow(o, "length", 0.0);
                return Undefined.Value;
            }

            var key = Index(length - 1);
            var value = Get(o, key);
            DeleteOrThrow(o, key);
            SetOrThrow(o, "length", length - 1);
            return value;
        });
        Method(p, "shift", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                SetOrThrow(o, "length", 0.0);
                return Undefined.Value;
            }

            var first = Get(o, "0");
            if (o is JsArray array && array.LengthWritable && array.NamedCount == 0 && array.Items.All(i => i is not Hole) && ArrayChainPlain(array))
            {
                array.Items.RemoveAt(0);
                return first;
            }

            for (var k = 1.0; k < length; k++)
            {
                Tick();
                MoveElement(o, Index(k), Index(k - 1));
            }

            DeleteOrThrow(o, Index(length - 1));
            SetOrThrow(o, "length", length - 1);
            return first;
        });
        Method(p, "unshift", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (a.Length > 0)
            {
                if (length + a.Length > MaxSafeInteger)
                {
                    throw TypeError("Unshift would exceed the maximum array length");
                }

                if (o is JsArray array && array.LengthWritable && array.Extensible && array.NamedCount == 0 && array.Items.All(i => i is not Hole) && ArrayChainPlain(array))
                {
                    array.Items.InsertRange(0, a);
                    return (double)array.Items.Count;
                }

                for (var k = length; k > 0; k--)
                {
                    Tick();
                    MoveElement(o, Index(k - 1), Index(k + a.Length - 1));
                }

                for (var j = 0; j < a.Length; j++)
                {
                    SetOrThrow(o, Index(j), a[j]);
                }
            }

            SetOrThrow(o, "length", length + a.Length);
            return length + a.Length;
        });
        Method(p, "indexOf", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                return -1.0;
            }

            for (var i = Clamp(A(a, 1), length, 0); i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key) && StrictEquals(Get(o, key), A(a, 0)))
                {
                    return i;
                }
            }

            return -1.0;
        });
        Method(p, "lastIndexOf", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                return -1.0;
            }

            var n = a.Length > 1 ? ToIntegerOrInfinity(a[1]) : length - 1;
            for (var i = n >= 0 ? Math.Min(n, length - 1) : length + n; i >= 0; i--)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key) && StrictEquals(Get(o, key), A(a, 0)))
                {
                    return i;
                }
            }

            return -1.0;
        });
        Method(p, "includes", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                return false;
            }

            for (var i = Clamp(A(a, 1), length, 0); i < length; i++)
            {
                Tick();
                if (SameValueZero(Get(o, Index(i)), A(a, 0)))
                {
                    return true;
                }
            }

            return false;
        });
        Method(p, "join", 1, (t, a) => Join(ToObject(t), A(a, 0) is Undefined ? "," : Operations.ToString(A(a, 0))));
        Method(p, "toString", 0, (t, _) =>
        {
            var o = ToObject(t);
            return Get(o, "join") is JsFunction join ? join.Call(o, []) : ObjectToString(o);
        });
        Method(p, "toLocaleString", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var builder = new StringBuilder();
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                if (i > 0)
                {
                    builder.Append(',');
                }

                var item = Get(o, Index(i));
                if (item is not (null or Undefined))
                {
                    builder.Append(Operations.ToString(CallMember(item, "toLocaleString", [], "toLocaleString")));
                }
            }

            return builder.ToString();
        });
        Method(p, "slice", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var start = Clamp(A(a, 0), length, 0);
            var end = Clamp(A(a, 1), length, length);
            var result = ArraySpeciesCreate(o, Math.Max(end - start, 0));
            var n = 0.0;
            for (var i = start; i < end; i++, n++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key))
                {
                    CreateData(result, Index(n), Get(o, key));
                }
            }

            SetOrThrow(result, "length", n);
            return result;
        });
        Method(p, "splice", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var start = Clamp(A(a, 0), length, 0);
            var deleteCount = a.Length == 0 ? 0 : a.Length == 1 ? length - start : Math.Min(Math.Max(ToIntegerOrInfinity(a[1]), 0), length - start);
            var items = a.Length > 2 ? a[2..] : [];
            if (length + items.Length - deleteCount > MaxSafeInteger)
            {
                throw TypeError("Splice would exceed the maximum array length");
            }

            var removed = ArraySpeciesCreate(o, deleteCount);
            for (var k = 0.0; k < deleteCount; k++)
            {
                Tick();
                var from = Index(start + k);
                if (HasProperty(o, from))
                {
                    CreateData(removed, Index(k), Get(o, from));
                }
            }

            SetOrThrow(removed, "length", deleteCount);
            if (items.Length < deleteCount)
            {
                for (var k = start; k < length - deleteCount; k++)
                {
                    Tick();
                    MoveElement(o, Index(k + deleteCount), Index(k + items.Length));
                }

                for (var k = length; k > length - deleteCount + items.Length; k--)
                {
                    Tick();
                    DeleteOrThrow(o, Index(k - 1));
                }
            }
            else if (items.Length > deleteCount)
            {
                for (var k = length - deleteCount; k > start; k--)
                {
                    Tick();
                    MoveElement(o, Index(k + deleteCount - 1), Index(k + items.Length - 1));
                }
            }

            for (var i = 0; i < items.Length; i++)
            {
                SetOrThrow(o, Index(start + i), items[i]);
            }

            SetOrThrow(o, "length", length - deleteCount + items.Length);
            return removed;
        });
        Method(p, "reverse", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var middle = Math.Floor(length / 2);
            for (var lower = 0.0; lower < middle; lower++)
            {
                Tick();
                var upper = length - lower - 1;
                string lowerKey = Index(lower), upperKey = Index(upper);
                var lowerExists = HasProperty(o, lowerKey);
                var lowerValue = lowerExists ? Get(o, lowerKey) : Undefined.Value;
                var upperExists = HasProperty(o, upperKey);
                var upperValue = upperExists ? Get(o, upperKey) : Undefined.Value;
                if (upperExists)
                {
                    SetOrThrow(o, lowerKey, upperValue);
                }
                else if (lowerExists)
                {
                    DeleteOrThrow(o, lowerKey);
                }

                if (lowerExists)
                {
                    SetOrThrow(o, upperKey, lowerValue);
                }
                else if (upperExists)
                {
                    DeleteOrThrow(o, upperKey);
                }
            }

            return o;
        });
        Method(p, "fill", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var start = Clamp(A(a, 1), length, 0);
            var end = Clamp(A(a, 2), length, length);
            for (var k = start; k < end; k++)
            {
                Tick();
                SetOrThrow(o, Index(k), A(a, 0));
            }

            return o;
        });
        Method(p, "copyWithin", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var to = Clamp(A(a, 0), length, 0);
            var from = Clamp(A(a, 1), length, 0);
            var final = Clamp(A(a, 2), length, length);
            var count = Math.Min(final - from, length - to);
            var direction = 1;
            if (from < to && to < from + count)
            {
                direction = -1;
                from += count - 1;
                to += count - 1;
            }

            for (; count > 0; count--, from += direction, to += direction)
            {
                Tick();
                MoveElement(o, Index(from), Index(to));
            }

            return o;
        });
        Method(p, "sort", 1, (t, a) =>
        {
            var comparer = A(a, 0) is Undefined ? null : A(a, 0) as JsFunction ?? throw TypeError("The comparison function must be either a function or undefined");
            var o = ToObject(t);
            var length = LengthOf(o);
            var values = new List<object>();
            for (var k = 0.0; k < length; k++)
            {
                Tick();
                var key = Index(k);
                if (HasProperty(o, key))
                {
                    values.Add(Get(o, key));
                }
            }

            var sorted = SortValues(values, comparer);
            var i = 0;
            for (; i < sorted.Count; i++)
            {
                SetOrThrow(o, Index(i), sorted[i]);
            }

            for (var k = (double)i; k < length; k++)
            {
                Tick();
                DeleteOrThrow(o, Index(k));
            }

            return o;
        });
        Method(p, "toSorted", 1, (t, a) =>
        {
            var comparer = A(a, 0) is Undefined ? null : A(a, 0) as JsFunction ?? throw TypeError("The comparison function must be either a function or undefined");
            var o = ToObject(t);
            var length = LengthOf(o);
            var result = NewArrayOfLength(length);
            var values = new List<object>();
            for (var k = 0.0; k < length; k++)
            {
                Tick();
                values.Add(Get(o, Index(k)));
            }

            result.Items.Clear();
            result.Items.AddRange(SortValues(values, comparer));
            return result;
        });
        Method(p, "toReversed", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var result = NewArrayOfLength(length);
            for (var k = 0.0; k < length; k++)
            {
                Tick();
                result.Items[(int)k] = Get(o, Index(length - k - 1));
            }

            return result;
        });
        Method(p, "toSpliced", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var start = Clamp(A(a, 0), length, 0);
            var skip = a.Length == 0 ? 0 : a.Length == 1 ? length - start : Math.Min(Math.Max(ToIntegerOrInfinity(a[1]), 0), length - start);
            var items = a.Length > 2 ? a[2..] : [];
            var newLength = length + items.Length - skip;
            if (newLength > MaxSafeInteger)
            {
                throw TypeError("Invalid array length");
            }

            var result = NewArrayOfLength(newLength);
            var i = 0;
            for (var k = 0.0; k < start; k++)
            {
                Tick();
                result.Items[i++] = Get(o, Index(k));
            }

            foreach (var item in items)
            {
                result.Items[i++] = item;
            }

            for (var k = start + skip; k < length; k++)
            {
                Tick();
                result.Items[i++] = Get(o, Index(k));
            }

            return result;
        });
        Method(p, "with", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var relative = ToIntegerOrInfinity(A(a, 0));
            var index = relative >= 0 ? relative : length + relative;
            if (index >= length || index < 0)
            {
                throw new JsThrow(MakeError("RangeError", "Invalid index : " + NumberToString(relative)));
            }

            var result = NewArrayOfLength(length);
            for (var k = 0.0; k < length; k++)
            {
                Tick();
                result.Items[(int)k] = k == index ? A(a, 1) : Get(o, Index(k));
            }

            return result;
        });

        // The callback methods: each visits the indices below the length it read first, skipping holes where the spec does.
        Method(p, "forEach", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key))
                {
                    callback.Call(A(a, 1), [Get(o, key), i, o]);
                }
            }

            return Undefined.Value;
        });
        Method(p, "map", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            var result = ArraySpeciesCreate(o, length);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key))
                {
                    CreateData(result, key, callback.Call(A(a, 1), [Get(o, key), i, o]));
                }
            }

            return result;
        });
        Method(p, "filter", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            var result = ArraySpeciesCreate(o, 0);
            var to = 0.0;
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key))
                {
                    var value = Get(o, key);
                    if (ToBoolean(callback.Call(A(a, 1), [value, i, o])))
                    {
                        CreateData(result, Index(to++), value);
                    }
                }
            }

            return result;
        });
        Method(p, "some", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key) && ToBoolean(callback.Call(A(a, 1), [Get(o, key), i, o])))
                {
                    return true;
                }
            }

            return false;
        });
        Method(p, "every", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key) && !ToBoolean(callback.Call(A(a, 1), [Get(o, key), i, o])))
                {
                    return false;
                }
            }

            return true;
        });
        Method(p, "find", 1, (t, a) => Find(t, a, fromEnd: false, wantIndex: false));
        Method(p, "findIndex", 1, (t, a) => Find(t, a, fromEnd: false, wantIndex: true));
        Method(p, "findLast", 1, (t, a) => Find(t, a, fromEnd: true, wantIndex: false));
        Method(p, "findLastIndex", 1, (t, a) => Find(t, a, fromEnd: true, wantIndex: true));
        Method(p, "reduce", 1, (t, a) => Reduce(t, a, fromEnd: false));
        Method(p, "reduceRight", 1, (t, a) => Reduce(t, a, fromEnd: true));
        Method(p, "flat", 0, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var depth = A(a, 0) is Undefined ? 1 : Math.Max(ToIntegerOrInfinity(A(a, 0)), 0);
            var result = ArraySpeciesCreate(o, 0);
            Flatten(result, o, length, 0, depth, null, Undefined.Value);
            return result;
        });
        Method(p, "flatMap", 1, (t, a) =>
        {
            var (o, length, callback) = CallbackIteration(t, a);
            var result = ArraySpeciesCreate(o, 0);
            Flatten(result, o, length, 0, 1, callback, A(a, 1));
            return result;
        });
        Method(p, "concat", 1, (t, a) =>
        {
            var o = ToObject(t);
            var result = ArraySpeciesCreate(o, 0);
            var n = 0.0;
            foreach (var item in a.Prepend(o))
            {
                if (item is JsObject array && IsConcatSpreadable(array))
                {
                    var length = LengthOf(array);
                    if (n + length > MaxSafeInteger)
                    {
                        throw TypeError("Invalid array length");
                    }

                    for (var k = 0.0; k < length; k++, n++)
                    {
                        Tick();
                        var key = Index(k);
                        if (HasProperty(array, key))
                        {
                            CreateData(result, Index(n), Get(array, key));
                        }
                    }
                }
                else
                {
                    if (n >= MaxSafeInteger)
                    {
                        throw TypeError("Invalid array length");
                    }

                    CreateData(result, Index(n++), item);
                }
            }

            SetOrThrow(result, "length", n);
            return result;
        });
    }

    private JsFunction _arrayConstructor = null!;

    private object _arraySpeciesGetter = null!;

    /// <summary>
    /// ArraySpeciesCreate (ECMA-262 10.4.2.3): a plain array unless the original is an array whose constructor names another
    /// constructor through Symbol.species. The intrinsic Array with its own species getter takes the short way.
    /// </summary>
    private JsObject ArraySpeciesCreate(JsObject original, double length)
    {
        if (!IsArray(original))
        {
            return NewArrayOfLength(length);
        }

        var constructor = Get(original, "constructor");
        if (ReferenceEquals(constructor, _arrayConstructor) && ReferenceEquals(_arrayConstructor.GetOwnKey(JsSymbol.Species)?.Getter, _arraySpeciesGetter))
        {
            return NewArrayOfLength(length);
        }

        if (constructor is JsObject c)
        {
            constructor = Get(c, JsSymbol.Species);
            if (constructor is null)
            {
                constructor = Undefined.Value;
            }
        }

        if (constructor is Undefined)
        {
            return NewArrayOfLength(length);
        }

        return constructor is JsFunction { IsConstructor: true } species
            ? (JsObject)species.Construct([length], species)
            : throw TypeError("object.constructor[Symbol.species] is not a constructor");
    }

    /// <summary>IsConcatSpreadable (ECMA-262 23.1.3.2.1): Symbol.isConcatSpreadable decides, else whether it is an array.</summary>
    private static bool IsConcatSpreadable(JsObject o) =>
        Get(o, JsSymbol.IsConcatSpreadable) is var spreadable && spreadable is not Undefined ? ToBoolean(spreadable) : IsArray(o);

    private static bool ArrayChainPlain(JsArray array) =>
        array.Prototype is { } proto && proto.OwnKeys().All(k => !JsObject.IsIndex(k)) && (proto.Prototype?.OwnKeys().All(k => !JsObject.IsIndex(k)) ?? true);

    /// <summary>The move step of shift, unshift, splice and copyWithin: copies an element or deletes the target of a hole.</summary>
    private static void MoveElement(JsObject o, string from, string to)
    {
        if (HasProperty(o, from))
        {
            SetOrThrow(o, to, Get(o, from));
        }
        else
        {
            DeleteOrThrow(o, to);
        }
    }

    private (JsObject O, double Length, JsFunction Callback) CallbackIteration(object thisValue, object[] args)
    {
        var o = ToObject(thisValue);
        var length = LengthOf(o);
        return (o, length, Callable(A(args, 0)));
    }

    private object Find(object thisValue, object[] args, bool fromEnd, bool wantIndex)
    {
        var (o, length, predicate) = CallbackIteration(thisValue, args);
        for (var n = 0.0; n < length; n++)
        {
            Tick();
            var i = fromEnd ? length - 1 - n : n;
            var value = Get(o, Index(i));
            if (ToBoolean(predicate.Call(A(args, 1), [value, i, o])))
            {
                return wantIndex ? i : value;
            }
        }

        return wantIndex ? -1.0 : Undefined.Value;
    }

    private object Reduce(object thisValue, object[] args, bool fromEnd)
    {
        var (o, length, callback) = CallbackIteration(thisValue, args);
        var n = 0.0;
        object accumulator;
        double Position(double step) => fromEnd ? length - 1 - step : step;
        if (args.Length > 1)
        {
            accumulator = args[1];
        }
        else
        {
            while (true)
            {
                if (n >= length)
                {
                    throw TypeError("Reduce of empty array with no initial value");
                }

                var key = Index(Position(n++));
                if (HasProperty(o, key))
                {
                    accumulator = Get(o, key);
                    break;
                }
            }
        }

        for (; n < length; n++)
        {
            Tick();
            var i = Position(n);
            var key = Index(i);
            if (HasProperty(o, key))
            {
                accumulator = callback.Call(Undefined.Value, [accumulator, Get(o, key), i, o]);
            }
        }

        return accumulator;
    }

    private double Flatten(JsObject target, JsObject source, double length, double start, double depth, JsFunction? mapper, object thisArg)
    {
        EnsureStack();
        var to = start;
        for (var i = 0.0; i < length; i++)
        {
            Tick();
            var key = Index(i);
            if (!HasProperty(source, key))
            {
                continue;
            }

            var element = Get(source, key);
            if (mapper is not null)
            {
                element = mapper.Call(thisArg, [element, i, source]);
            }

            if (depth > 0 && element is JsObject inner && IsArray(inner))
            {
                to = Flatten(target, inner, LengthOf(inner), to, depth - 1, null, Undefined.Value);
            }
            else
            {
                if (to >= MaxSafeInteger)
                {
                    throw TypeError("Invalid array length");
                }

                CreateData(target, Index(to++), element);
            }
        }

        return to;
    }

    /// <summary>SortIndexedProperties: a stable merge sort; undefined goes last, a comparator's NaN counts as equal.</summary>
    private List<object> SortValues(List<object> values, JsFunction? comparer)
    {
        var undefinedCount = values.Count(v => v is Undefined);
        var defined = values.Where(v => v is not Undefined).ToArray();
        int Compare(object x, object y)
        {
            Tick();
            if (comparer is not null)
            {
                var v = ToNumber(comparer.Call(Undefined.Value, [x, y]));
                return double.IsNaN(v) || v == 0 ? 0 : v < 0 ? -1 : 1;
            }

            return string.CompareOrdinal(Operations.ToString(x), Operations.ToString(y));
        }

        MergeSort(defined, new object[defined.Length], 0, defined.Length, Compare);
        var result = new List<object>(values.Count);
        result.AddRange(defined);
        result.AddRange(Enumerable.Repeat<object>(Undefined.Value, undefinedCount));
        return result;
    }

    private static void MergeSort(object[] items, object[] buffer, int from, int to, Func<object, object, int> compare)
    {
        if (to - from < 2)
        {
            return;
        }

        var middle = (from + to) / 2;
        MergeSort(items, buffer, from, middle, compare);
        MergeSort(items, buffer, middle, to, compare);
        int left = from, right = middle, k = from;
        while (left < middle && right < to)
        {
            buffer[k++] = compare(items[right], items[left]) < 0 ? items[right++] : items[left++];
        }

        while (left < middle)
        {
            buffer[k++] = items[left++];
        }

        while (right < to)
        {
            buffer[k++] = items[right++];
        }

        Array.Copy(buffer, from, items, from, to - from);
    }

    private string Join(JsObject o, string separator)
    {
        // The cycle check: the arrays being joined form a short stack, so a scan beats hashing each new array (#1636).
        foreach (var joining in _joining)
        {
            if (ReferenceEquals(joining, o))
            {
                return string.Empty;
            }
        }

        _joining.Add(o);

        try
        {
            var length = LengthOf(o);
            var builder = new StringBuilder();
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                if (i > 0)
                {
                    builder.Append(separator);
                }

                // A dense element of an array without named properties is read in place (#1419); a hole looks up the chain.
                var item = o is JsArray array && array.NamedCount == 0 && i < array.Items.Count && array.Items[(int)i] is var element
                    && element is not Hole ? element : Get(o, Index(i));
                if (item is string text)
                {
                    builder.Append(text);
                }
                else if (item is not (null or Undefined))
                {
                    builder.Append(Operations.ToString(item));
                }
            }

            return builder.ToString();
        }
        finally
        {
            _joining.RemoveAt(_joining.Count - 1);
        }
    }

    private readonly List<JsObject> _joining = [];

    private JsArray NewArray(object[] args, JsObject prototype)
    {
        var array = new JsArray(prototype);
        if (args is [double length])
        {
            if (length != ToUint32(length))
            {
                throw new JsThrow(MakeError("RangeError", "Invalid array length"));
            }

            array.SetLength((uint)length);
        }
        else
        {
            array.Items.AddRange(args);
        }

        return array;
    }

    private static string Index(double i) => i < int.MaxValue ? ((int)i).ToString(CultureInfo.InvariantCulture) : NumberToString(i);
}
