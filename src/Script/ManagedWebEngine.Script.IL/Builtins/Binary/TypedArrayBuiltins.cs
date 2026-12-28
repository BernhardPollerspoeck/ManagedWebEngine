using System.Numerics;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// %TypedArray% and the typed array constructors (ECMAScript 2025, 23.2), Float16Array and the BigInt arrays included:
/// views over an ArrayBuffer's bytes, with the detached and out-of-bounds checks of resizable buffers.
/// </summary>
internal sealed partial class Realm
{
    private readonly Dictionary<ElementKind, (JsFunction Constructor, JsObject Prototype)> _typedArrays = [];

    private static string NameOf(ElementKind kind) => kind + "Array";

    /// <summary>A typed array of this realm over a copy of <paramref name="bytes"/> (the bindings' pixels and buffers).</summary>
    public JsTypedArray NewTypedArray(ElementKind kind, ReadOnlySpan<byte> bytes)
    {
        var buffer = new JsArrayBuffer(ArrayBufferPrototype, bytes.Length, null);
        bytes.CopyTo(buffer.Data);
        return new JsTypedArray(_typedArrays[kind].Prototype, kind, buffer, 0, bytes.Length / Elements.Size(kind));
    }

    /// <summary>An ArrayBuffer over <paramref name="bytes"/> (no copy), for the bindings (WebAssembly memories, byte results).</summary>
    public JsArrayBuffer ArrayBufferOver(byte[] bytes)
    {
        var buffer = new JsArrayBuffer(ArrayBufferPrototype, 0, null) { Data = bytes };
        buffer.ByteLength = bytes.Length;
        return buffer;
    }

    /// <summary>A typed array of <paramref name="kind"/> over <paramref name="bytes"/> (no copy), for the bindings' byte results (#1578).</summary>
    public JsTypedArray TypedArrayOver(ElementKind kind, byte[] bytes) =>
        new(_typedArrays[kind].Prototype, kind, ArrayBufferOver(bytes), 0, bytes.Length / Elements.Size(kind));

    /// <summary>ValidateTypedArray: a typed array that is in bounds.</summary>
    private static JsTypedArray ValidTypedArray(object t, string method)
    {
        if (t is not JsTypedArray typed)
        {
            throw TypeError($"this is not a typed array.");
        }

        return typed.IsOutOfBounds ? throw TypeError($"Cannot perform {method} on a detached or out-of-bounds TypedArray") : typed;
    }

    private JsTypedArray AllocateTypedArray(ElementKind kind, JsObject prototype, double length)
    {
        var size = Elements.Size(kind);
        if (length * size > MaxBufferLength)
        {
            throw RangeError($"Invalid typed array length: {NumberToString(length)}");
        }

        var buffer = AllocateArrayBuffer(null, length * size, null);
        return new JsTypedArray(prototype, kind, buffer, 0, (int)length);
    }

    /// <summary>A typed array of <paramref name="kind"/> over <paramref name="bytes"/> (no copy), for the bindings' results (#1577).</summary>
    public JsTypedArray NewTypedArray(ElementKind kind, byte[] bytes)
    {
        var buffer = new JsArrayBuffer(ArrayBufferPrototype, 0, null) { Data = bytes };
        buffer.ByteLength = bytes.Length;
        return new JsTypedArray(_typedArrays[kind].Prototype, kind, buffer, 0, bytes.Length / Elements.Size(kind));
    }

    /// <summary>TypedArrayCreateFromConstructor: constructs and validates (with one length argument, at least that long).</summary>
    private static JsTypedArray CreateFromConstructor(JsFunction constructor, object[] arguments)
    {
        if (!constructor.IsConstructor)
        {
            throw TypeError("not a constructor");
        }

        var result = ValidTypedArray(constructor.Construct(arguments, constructor), "construct");
        if (arguments is [double length] && result.Length < length)
        {
            throw TypeError("The typed array constructor made a too short array");
        }

        return result;
    }

    /// <summary>TypedArraySpeciesCreate: the species constructor's result, of the same content type.</summary>
    private JsTypedArray SpeciesCreate(JsTypedArray exemplar, object[] arguments)
    {
        var constructor = SpeciesConstructor(exemplar, _typedArrays[exemplar.Kind].Constructor);
        var result = CreateFromConstructor(constructor, arguments);
        return Elements.IsBigInt(result.Kind) != Elements.IsBigInt(exemplar.Kind)
            ? throw TypeError("The species constructor made a typed array of the other content type")
            : result;
    }

    private void SetUpTypedArrays()
    {
        var p = new JsObject(ObjectPrototype);
        var typedArray = Constructor("TypedArray", 0, p, (_, _) => throw TypeError("Abstract class TypedArray not directly constructable"),
            (_, _) => throw TypeError("Abstract class TypedArray not directly constructable"));
        GlobalObject.DeleteOwn("TypedArray");
        SpeciesGetter(typedArray);
        Method(typedArray, "from", 1, (t, a) =>
        {
            if (t is not JsFunction { IsConstructor: true } constructor)
            {
                throw TypeError($"{ToDisplay(t)} is not a constructor");
            }

            var mapper = A(a, 1) is Undefined ? null : A(a, 1) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 1))} is not a function");
            List<object> values;
            if (GetMethod(A(a, 0), JsSymbol.Iterator) is { } usingIterator)
            {
                values = [];
                var record = Iteration.GetIteratorFromMethod(A(a, 0), usingIterator);
                while (Iteration.Step(record))
                {
                    values.Add(record.Value);
                }
            }
            else
            {
                var source = ToObject(A(a, 0));
                var length = LengthOf(source);
                var fromArrayLike = CreateFromConstructor(constructor, [length]);
                for (var k = 0; k < length; k++)
                {
                    var item = Get(source, Iteration.Index(k));
                    Set(fromArrayLike, Iteration.Index(k), mapper is null ? item : mapper.Call(A(a, 2), [item, (double)k]), true);
                }

                return fromArrayLike;
            }

            var target = CreateFromConstructor(constructor, [(double)values.Count]);
            for (var k = 0; k < values.Count; k++)
            {
                var value = mapper is null ? values[k] : mapper.Call(A(a, 2), [values[k], (double)k]);
                Set(target, Iteration.Index(k), value, true);
            }

            return target;
        });
        Method(typedArray, "of", 0, (t, a) =>
        {
            if (t is not JsFunction { IsConstructor: true } constructor)
            {
                throw TypeError($"{ToDisplay(t)} is not a constructor");
            }

            var target = CreateFromConstructor(constructor, [(double)a.Length]);
            for (var k = 0; k < a.Length; k++)
            {
                Set(target, Iteration.Index(k), a[k], true);
            }

            return target;
        });

        // ----- %TypedArray%.prototype -----
        Getter(p, "buffer", "buffer", t => t is JsTypedArray typed ? typed.Buffer : throw TypeError("this is not a typed array."));
        Getter(p, "byteLength", "byteLength", t => t is JsTypedArray typed ? (double)typed.ByteLength : throw TypeError("this is not a typed array."));
        Getter(p, "byteOffset", "byteOffset", t => t is JsTypedArray typed ? typed.IsOutOfBounds ? 0.0 : typed.ByteOffset : throw TypeError("this is not a typed array."));
        Getter(p, "length", "length", t => t is JsTypedArray typed ? (double)typed.Length : throw TypeError("this is not a typed array."));
        Getter(p, JsSymbol.ToStringTag, "[Symbol.toStringTag]", t => t is JsTypedArray typed ? NameOf(typed.Kind) : Undefined.Value);

        JsFunction Callback(object f) => f as JsFunction ?? throw TypeError($"{ToDisplay(f)} is not a function");

        Method(p, "at", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.at");
            double length = o.Length;
            var relative = ToIntegerOrInfinity(A(a, 0));
            var k = relative >= 0 ? relative : length + relative;
            return k < 0 || k >= length ? Undefined.Value : o.GetElement(k);
        });
        Method(p, "copyWithin", 2, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.copyWithin");
            double length = o.Length;
            var to = Clamp(A(a, 0), length, 0);
            var from = Clamp(A(a, 1), length, 0);
            var final = Clamp(A(a, 2), length, length);
            var count = Math.Min(final - from, length - to);
            if (count > 0)
            {
                if (o.IsOutOfBounds)
                {
                    throw TypeError("Cannot perform %TypedArray%.prototype.copyWithin on a detached or out-of-bounds TypedArray");
                }

                var size = o.ElementSize;
                var byteLength = o.ByteLength;
                var fromByte = (int)from * size + o.ByteOffset;
                var toByte = (int)to * size + o.ByteOffset;
                var countBytes = (int)count * size;
                var limit = o.ByteOffset + byteLength;
                countBytes = Math.Min(countBytes, Math.Min(limit - fromByte, limit - toByte));
                if (countBytes > 0)
                {
                    Array.Copy(o.Buffer.Data, fromByte, o.Buffer.Data, toByte, countBytes);
                }
            }

            return o;
        });
        Method(p, "entries", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ValidTypedArray(t, "%TypedArray%.prototype.entries"), "entries"));
        Method(p, "keys", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ValidTypedArray(t, "%TypedArray%.prototype.keys"), "keys"));
        var values = Method(p, "values", 0, (t, _) => new ArrayIterator(ArrayIteratorPrototype, ValidTypedArray(t, "%TypedArray%.prototype.values"), "values"));
        p.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(values, Hidden));
        Method(p, "every", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.every");
            var length = o.Length;
            var f = Callback(A(a, 0));
            for (var k = 0; k < length; k++)
            {
                if (!ToBoolean(f.Call(A(a, 1), [o.GetElement(k), (double)k, o])))
                {
                    return false;
                }
            }

            return true;
        });
        Method(p, "some", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.some");
            var length = o.Length;
            var f = Callback(A(a, 0));
            for (var k = 0; k < length; k++)
            {
                if (ToBoolean(f.Call(A(a, 1), [o.GetElement(k), (double)k, o])))
                {
                    return true;
                }
            }

            return false;
        });
        Method(p, "fill", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.fill");
            double length = o.Length;
            var value = Elements.Convert(o.Kind, A(a, 0));
            var k = Clamp(A(a, 1), length, 0);
            var final = Clamp(A(a, 2), length, length);
            if (o.IsOutOfBounds)
            {
                throw TypeError("Cannot perform %TypedArray%.prototype.fill on a detached or out-of-bounds TypedArray");
            }

            final = Math.Min(final, o.Length);
            for (; k < final; k++)
            {
                Elements.Write(o.Buffer.Data, o.ByteOffset + (int)k * o.ElementSize, o.Kind, value);
            }

            return o;
        });
        Method(p, "filter", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.filter");
            var length = o.Length;
            var f = Callback(A(a, 0));
            var kept = new List<object>();
            for (var k = 0; k < length; k++)
            {
                var value = o.GetElement(k);
                if (ToBoolean(f.Call(A(a, 1), [value, (double)k, o])))
                {
                    kept.Add(value);
                }
            }

            var result = SpeciesCreate(o, [(double)kept.Count]);
            for (var n = 0; n < kept.Count; n++)
            {
                Set(result, Iteration.Index(n), kept[n], true);
            }

            return result;
        });
        foreach (var (name, fromEnd, wantIndex) in new[] { ("find", false, false), ("findIndex", false, true), ("findLast", true, false), ("findLastIndex", true, true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var o = ValidTypedArray(t, "%TypedArray%.prototype." + name);
                var length = o.Length;
                var f = Callback(A(a, 0));
                for (var i = 0; i < length; i++)
                {
                    var k = fromEnd ? length - 1 - i : i;
                    var value = o.GetElement(k);
                    if (ToBoolean(f.Call(A(a, 1), [value, (double)k, o])))
                    {
                        return wantIndex ? (double)k : value;
                    }
                }

                return wantIndex ? -1.0 : Undefined.Value;
            });
        }

        Method(p, "forEach", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.forEach");
            var length = o.Length;
            var f = Callback(A(a, 0));
            for (var k = 0; k < length; k++)
            {
                f.Call(A(a, 1), [o.GetElement(k), (double)k, o]);
            }

            return Undefined.Value;
        });
        Method(p, "includes", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.includes");
            double length = o.Length;
            if (length == 0)
            {
                return false;
            }

            var n = ToIntegerOrInfinity(A(a, 1));
            if (n == double.PositiveInfinity)
            {
                return false;
            }

            for (var k = n >= 0 ? n : Math.Max(length + n, 0); k < length; k++)
            {
                if (SameValueZero(o.GetElement(k), A(a, 0)))
                {
                    return true;
                }
            }

            return false;
        });
        Method(p, "indexOf", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.indexOf");
            double length = o.Length;
            if (length == 0)
            {
                return -1.0;
            }

            var n = ToIntegerOrInfinity(A(a, 1));
            if (n == double.PositiveInfinity)
            {
                return -1.0;
            }

            for (var k = n >= 0 ? n : Math.Max(length + n, 0); k < length; k++)
            {
                if (o.IsValidIndex(k) && StrictEquals(o.GetElement(k), A(a, 0)))
                {
                    return k == 0 ? 0.0 : k;
                }
            }

            return -1.0;
        });
        Method(p, "lastIndexOf", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.lastIndexOf");
            double length = o.Length;
            if (length == 0)
            {
                return -1.0;
            }

            var n = a.Length > 1 ? ToIntegerOrInfinity(a[1]) : length - 1;
            if (n == double.NegativeInfinity)
            {
                return -1.0;
            }

            for (var k = n >= 0 ? Math.Min(n, length - 1) : length + n; k >= 0; k--)
            {
                if (o.IsValidIndex(k) && StrictEquals(o.GetElement(k), A(a, 0)))
                {
                    return k == 0 ? 0.0 : k;
                }
            }

            return -1.0;
        });
        Method(p, "join", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.join");
            var length = o.Length;
            var separator = A(a, 0) is Undefined ? "," : Operations.ToString(A(a, 0));
            var text = new StringBuilder();
            for (var k = 0; k < length; k++)
            {
                if (k > 0)
                {
                    text.Append(separator);
                }

                if (o.GetElement(k) is var element && element is not Undefined)
                {
                    text.Append(Operations.ToString(element));
                }
            }

            return text.ToString();
        });
        Method(p, "map", 1, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.map");
            var length = o.Length;
            var f = Callback(A(a, 0));
            var result = SpeciesCreate(o, [(double)length]);
            for (var k = 0; k < length; k++)
            {
                Set(result, Iteration.Index(k), f.Call(A(a, 1), [o.GetElement(k), (double)k, o]), true);
            }

            return result;
        });
        foreach (var (name, fromEnd) in new[] { ("reduce", false), ("reduceRight", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var o = ValidTypedArray(t, "%TypedArray%.prototype." + name);
                var length = o.Length;
                var f = Callback(A(a, 0));
                var i = 0;
                object accumulator;
                if (a.Length >= 2)
                {
                    accumulator = a[1];
                }
                else if (length == 0)
                {
                    throw TypeError("Reduce of empty array with no initial value");
                }
                else
                {
                    accumulator = o.GetElement(fromEnd ? length - 1 : 0);
                    i = 1;
                }

                for (; i < length; i++)
                {
                    var k = fromEnd ? length - 1 - i : i;
                    accumulator = f.Call(Undefined.Value, [accumulator, o.GetElement(k), (double)k, o]);
                }

                return accumulator;
            });
        }

        Method(p, "reverse", 0, (t, _) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.reverse");
            var length = o.Length;
            for (int lower = 0, upper = length - 1; lower < upper; lower++, upper--)
            {
                var lowerValue = o.GetElement(lower);
                var upperValue = o.GetElement(upper);
                Elements.Write(o.Buffer.Data, o.ByteOffset + lower * o.ElementSize, o.Kind, upperValue);
                Elements.Write(o.Buffer.Data, o.ByteOffset + upper * o.ElementSize, o.Kind, lowerValue);
            }

            return o;
        });
        Method(p, "toReversed", 0, (t, _) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.toReversed");
            var length = o.Length;
            var result = AllocateTypedArray(o.Kind, _typedArrays[o.Kind].Prototype, length);
            for (var k = 0; k < length; k++)
            {
                result.SetElement(k, o.GetElement(length - 1 - k));
            }

            return result;
        });
        Method(p, "set", 1, (t, a) =>
        {
            if (t is not JsTypedArray target)
            {
                throw TypeError("this is not a typed array.");
            }

            var offset = ToIntegerOrInfinity(A(a, 1));
            if (offset < 0)
            {
                throw RangeError("offset is out of bounds");
            }

            if (target.IsOutOfBounds)
            {
                throw TypeError("Cannot perform %TypedArray%.prototype.set on a detached or out-of-bounds TypedArray");
            }

            double targetLength = target.Length;
            if (A(a, 0) is JsTypedArray source)
            {
                if (source.IsOutOfBounds)
                {
                    throw TypeError("Cannot perform %TypedArray%.prototype.set on a detached or out-of-bounds TypedArray");
                }

                if (Elements.IsBigInt(source.Kind) != Elements.IsBigInt(target.Kind))
                {
                    throw TypeError("Cannot mix BigInt and other types, use explicit conversions");
                }

                var sourceLength = source.Length;
                if (offset == double.PositiveInfinity || sourceLength + offset > targetLength)
                {
                    throw RangeError("offset is out of bounds");
                }

                // Read everything first: source and target may share the buffer.
                var items = new object[sourceLength];
                for (var k = 0; k < sourceLength; k++)
                {
                    items[k] = source.GetElement(k);
                }

                for (var k = 0; k < sourceLength; k++)
                {
                    Elements.Write(target.Buffer.Data, target.ByteOffset + ((int)offset + k) * target.ElementSize, target.Kind, items[k]);
                }

                return Undefined.Value;
            }

            var src = ToObject(A(a, 0));
            var srcLength = LengthOf(src);
            if (offset == double.PositiveInfinity || srcLength + offset > targetLength)
            {
                throw RangeError("offset is out of bounds");
            }

            for (var k = 0; k < srcLength; k++)
            {
                target.SetElement(offset + k, Get(src, Iteration.Index(k)));
            }

            return Undefined.Value;
        });
        Method(p, "slice", 2, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.slice");
            double length = o.Length;
            var start = Clamp(A(a, 0), length, 0);
            var final = Clamp(A(a, 1), length, length);
            var count = Math.Max(final - start, 0);
            var result = SpeciesCreate(o, [count]);
            if (count > 0)
            {
                if (o.IsOutOfBounds)
                {
                    throw TypeError("Cannot perform %TypedArray%.prototype.slice on a detached or out-of-bounds TypedArray");
                }

                final = Math.Min(final, o.Length);
                if (result.Kind == o.Kind)
                {
                    var size = o.ElementSize;
                    var srcByte = o.ByteOffset + (int)start * size;
                    var limit = Math.Min(o.ByteOffset + o.ByteLength, srcByte + (int)(final - start) * size);
                    var targetByte = result.ByteOffset;
                    for (var i = srcByte; i < limit; i++)
                    {
                        result.Buffer.Data[targetByte++] = o.Buffer.Data[i];
                    }
                }
                else
                {
                    for (int k = (int)start, n = 0; k < final; k++, n++)
                    {
                        Set(result, Iteration.Index(n), o.GetElement(k), true);
                    }
                }
            }

            return result;
        });

        object[] SortedElements(JsTypedArray o, object comparator)
        {
            var length = o.Length;
            var items = new object[length];
            for (var k = 0; k < length; k++)
            {
                items[k] = o.GetElement(k);
            }

            Comparison<object> compare = comparator is JsFunction f
                ? (x, y) =>
                {
                    var v = ToNumber(f.Call(Undefined.Value, [x, y]));
                    return double.IsNaN(v) ? 0 : Math.Sign(v);
                }
                : CompareElements;
            MergeSort(items, compare);
            return items;
        }

        Method(p, "sort", 1, (t, a) =>
        {
            if (A(a, 0) is not (Undefined or JsFunction))
            {
                throw TypeError("The comparison function must be either a function or undefined");
            }

            var o = ValidTypedArray(t, "%TypedArray%.prototype.sort");
            var items = SortedElements(o, A(a, 0));
            for (var k = 0; k < items.Length; k++)
            {
                if (o.IsValidIndex(k))
                {
                    Elements.Write(o.Buffer.Data, o.ByteOffset + k * o.ElementSize, o.Kind, items[k]);
                }
            }

            return o;
        });
        Method(p, "toSorted", 1, (t, a) =>
        {
            if (A(a, 0) is not (Undefined or JsFunction))
            {
                throw TypeError("The comparison function must be either a function or undefined");
            }

            var o = ValidTypedArray(t, "%TypedArray%.prototype.toSorted");
            var result = AllocateTypedArray(o.Kind, _typedArrays[o.Kind].Prototype, o.Length);
            var items = SortedElements(o, A(a, 0));
            for (var k = 0; k < items.Length; k++)
            {
                result.SetElement(k, items[k]);
            }

            return result;
        });
        Method(p, "subarray", 2, (t, a) =>
        {
            if (t is not JsTypedArray o)
            {
                throw TypeError("this is not a typed array.");
            }

            double length = o.Length;
            var begin = Clamp(A(a, 0), length, 0);
            var size = o.ElementSize;
            var beginByteOffset = o.ByteOffset + begin * size;
            object[] arguments;
            if (o.FixedLength is null && A(a, 1) is Undefined)
            {
                arguments = [o.Buffer, beginByteOffset];
            }
            else
            {
                var final = Clamp(A(a, 1), length, length);
                arguments = [o.Buffer, beginByteOffset, Math.Max(final - begin, 0)];
            }

            var constructor = SpeciesConstructor(o, _typedArrays[o.Kind].Constructor);
            var result = ValidTypedArray(constructor.Construct(arguments, constructor), "subarray");
            return Elements.IsBigInt(result.Kind) != Elements.IsBigInt(o.Kind)
                ? throw TypeError("The species constructor made a typed array of the other content type")
                : result;
        });
        Method(p, "toLocaleString", 0, (t, _) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.toLocaleString");
            var length = o.Length;
            var text = new StringBuilder();
            for (var k = 0; k < length; k++)
            {
                if (k > 0)
                {
                    text.Append(',');
                }

                if (o.GetElement(k) is var element && element is not (Undefined or null))
                {
                    text.Append(Operations.ToString(Operations.CallMember(element, "toLocaleString", [], "toLocaleString")));
                }
            }

            return text.ToString();
        });
        p.DefineOwn("toString", new PropertySlot(Get(ArrayPrototype, "toString"), Hidden));
        Method(p, "with", 2, (t, a) =>
        {
            var o = ValidTypedArray(t, "%TypedArray%.prototype.with");
            double length = o.Length;
            var relative = ToIntegerOrInfinity(A(a, 0));
            var index = relative >= 0 ? relative : length + relative;
            var value = Elements.Convert(o.Kind, A(a, 1));
            if (!o.IsValidIndex(index))
            {
                throw RangeError("Invalid typed array index");
            }

            var result = AllocateTypedArray(o.Kind, _typedArrays[o.Kind].Prototype, length);
            for (var k = 0; k < length; k++)
            {
                result.SetElement(k, k == index ? value : o.GetElement(k));
            }

            return result;
        });

        // ----- The constructors -----
        foreach (var kind in Enum.GetValues<ElementKind>())
        {
            var name = NameOf(kind);
            var size = Elements.Size(kind);
            var prototype = new JsObject(p);
            var ctor = Constructor(name, 3, prototype, (_, _) => throw TypeError($"Constructor {name} requires 'new'"),
                (a, nt) => ConstructTypedArray(kind, a, nt));
            ctor.Prototype = typedArray;
            ctor.DefineOwn("BYTES_PER_ELEMENT", new PropertySlot((double)size, PropertyFlags.None));
            prototype.DefineOwn("BYTES_PER_ELEMENT", new PropertySlot((double)size, PropertyFlags.None));
            _typedArrays[kind] = (ctor, prototype);
        }

        SetUpUint8ArrayBase64();
    }

    /// <summary>The typed array constructors' [[Construct]] (ECMAScript 2025, 23.2.5.1).</summary>
    private JsTypedArray ConstructTypedArray(ElementKind kind, object[] a, JsFunction newTarget)
    {
        var fallback = _typedArrays[kind].Prototype;
        var size = Elements.Size(kind);
        if (A(a, 0) is not JsObject first)
        {
            var length = ToIndex(A(a, 0));
            return AllocateTypedArray(kind, PrototypeFrom(newTarget, fallback), length);
        }

        var prototype = PrototypeFrom(newTarget, fallback);
        switch (first)
        {
            case JsTypedArray source:
                {
                    if (source.IsOutOfBounds)
                    {
                        throw TypeError("Cannot construct a typed array from a detached or out-of-bounds TypedArray");
                    }

                    if (Elements.IsBigInt(source.Kind) != Elements.IsBigInt(kind))
                    {
                        throw TypeError("Content type of the source does not match");
                    }

                    var length = source.Length;
                    var result = AllocateTypedArray(kind, prototype, length);
                    for (var k = 0; k < length; k++)
                    {
                        Elements.Write(result.Buffer.Data, k * size, kind, source.GetElement(k));
                    }

                    return result;
                }

            case JsArrayBuffer buffer:
                {
                    var offset = ToIndex(A(a, 1));
                    if (offset % size != 0)
                    {
                        throw RangeError($"start offset of {NameOf(kind)} should be a multiple of {size}");
                    }

                    double? newLength = A(a, 2) is Undefined ? null : ToIndex(A(a, 2));
                    if (buffer.Detached)
                    {
                        throw TypeError("Cannot perform Construct on a detached ArrayBuffer");
                    }

                    double bufferLength = buffer.ByteLength;
                    if (newLength is null && buffer.MaxByteLength is not null)
                    {
                        return offset > bufferLength
                            ? throw RangeError($"Start offset {NumberToString(offset)} is outside the bounds of the buffer")
                            : new JsTypedArray(prototype, kind, buffer, (int)offset, null);
                    }

                    double newByteLength;
                    if (newLength is null)
                    {
                        if (bufferLength % size != 0)
                        {
                            throw RangeError($"byte length of {NameOf(kind)} should be a multiple of {size}");
                        }

                        newByteLength = bufferLength - offset;
                        if (newByteLength < 0)
                        {
                            throw RangeError($"Start offset {NumberToString(offset)} is outside the bounds of the buffer");
                        }
                    }
                    else
                    {
                        newByteLength = newLength.Value * size;
                        if (offset + newByteLength > bufferLength)
                        {
                            throw RangeError($"Invalid typed array length: {NumberToString(newLength.Value)}");
                        }
                    }

                    return new JsTypedArray(prototype, kind, buffer, (int)offset, (int)(newByteLength / size));
                }

            default:
                {
                    List<object> values;
                    if (GetMethod(first, JsSymbol.Iterator) is { } usingIterator)
                    {
                        values = [];
                        var record = Iteration.GetIteratorFromMethod(first, usingIterator);
                        while (Iteration.Step(record))
                        {
                            values.Add(record.Value);
                        }
                    }
                    else
                    {
                        // An array-like: its length is checked by the allocation before any element is read.
                        var length = LengthOf(first);
                        var fromArrayLike = AllocateTypedArray(kind, prototype, length);
                        for (var i = 0; i < length; i++)
                        {
                            fromArrayLike.SetElement(i, Get(first, Iteration.Index(i)));
                        }

                        return fromArrayLike;
                    }

                    var result = AllocateTypedArray(kind, prototype, values.Count);
                    for (var k = 0; k < values.Count; k++)
                    {
                        result.SetElement(k, values[k]);
                    }

                    return result;
                }
        }
    }

    /// <summary>The default sort order of typed arrays: numeric, -0 before +0, NaN last.</summary>
    private static int CompareElements(object x, object y)
    {
        if (x is BigInteger bx && y is BigInteger by)
        {
            return bx.CompareTo(by);
        }

        var a = (double)x;
        var b = (double)y;
        if (double.IsNaN(a))
        {
            return double.IsNaN(b) ? 0 : 1;
        }

        if (double.IsNaN(b))
        {
            return -1;
        }

        if (a == 0 && b == 0)
        {
            return double.IsNegative(a) == double.IsNegative(b) ? 0 : double.IsNegative(a) ? -1 : 1;
        }

        return a.CompareTo(b);
    }

    /// <summary>A stable merge sort; the comparison may run script and throw.</summary>
    private static void MergeSort(object[] items, Comparison<object> compare)
    {
        if (items.Length < 2)
        {
            return;
        }

        var buffer = new object[items.Length];
        for (var width = 1; width < items.Length; width *= 2)
        {
            for (var lo = 0; lo < items.Length; lo += 2 * width)
            {
                int mid = Math.Min(lo + width, items.Length), hi = Math.Min(lo + 2 * width, items.Length);
                int i = lo, j = mid, k = lo;
                while (i < mid && j < hi)
                {
                    buffer[k++] = compare(items[j], items[i]) < 0 ? items[j++] : items[i++];
                }

                while (i < mid)
                {
                    buffer[k++] = items[i++];
                }

                while (j < hi)
                {
                    buffer[k++] = items[j++];
                }
            }

            Array.Copy(buffer, items, items.Length);
        }
    }
}
