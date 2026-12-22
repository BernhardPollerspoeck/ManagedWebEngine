using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ManagedWebEngine.Dom;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The structured clone (HTML StructuredSerializeWithTransfer and StructuredDeserialize, #1469) and the handles of remote
/// objects it takes its values by: primitives, plain objects, arrays, Date, RegExp, Map, Set, ArrayBuffer (copied, or
/// moved and detached when in the transfer list), typed arrays and SharedArrayBuffer, also with cycles. A
/// SharedArrayBuffer travels as its memory itself (<see cref="ClonedArrayBuffer.Shared"/>), only from and into a cross-origin
/// isolated realm, as in Chrome; every realm that receives the same memory gets the same <see cref="SharedBlock"/>, so
/// Atomics.wait and notify meet across realms and threads. Anything else (functions, symbols, proxies, other host objects,
/// message ports) is a DataCloneError.
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The shared memory by its bytes, so a SharedArrayBuffer received by another realm has the same block.</summary>
    private static readonly ConditionalWeakTable<byte[], SharedBlock> SharedBlocks = new();

    private readonly Dictionary<string, object> _handles = new(StringComparer.Ordinal);
    private int _nextHandle;

    /// <summary>
    /// Evaluates <paramref name="expression"/> as an indirect eval and returns its value, an object as a handle (no value by
    /// JSON and no awaiting of promises yet: those come back as an error).
    /// </summary>
    public Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options)
    {
        if (options.ReturnByValue || options.AwaitPromise)
        {
            return Task.FromResult(new ScriptEvaluation(null, NotSupported("Returning values by value or awaiting them")));
        }

        object value = Undefined.Value;
        var result = Run(_options.DocumentUrl, () => value = IndirectEval(expression));
        return Task.FromResult(result.Error is { } error ? new ScriptEvaluation(null, error) : new ScriptEvaluation(ToScriptValue(value)));
    }

    public void ReleaseObject(string objectId) => _handles.Remove(objectId);

    public StructuredData Serialize(ScriptArgument value, IReadOnlyList<ScriptArgument>? transfer = null)
    {
        var previous = CurrentRealm;
        CurrentRealm = this;
        try
        {
            var root = FromArgument(value);
            var buffers = new List<JsArrayBuffer>();
            foreach (var entry in transfer ?? [])
            {
                if (FromArgument(entry) is not JsArrayBuffer { Shared: null, Detached: false } buffer || buffers.Contains(buffer))
                {
                    throw CloneError("Only distinct ArrayBuffers that are not detached can be transferred by the own engine.");
                }

                buffers.Add(buffer);
            }

            var memo = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
            foreach (var buffer in buffers)
            {
                memo[buffer] = new ClonedArrayBuffer(buffer.Data.AsSpan(0, buffer.ByteLength).ToArray());
            }

            var data = new StructuredData(SerializeValue(root, memo), []);
            foreach (var buffer in buffers)
            {
                buffer.Detach();
            }

            return data;
        }
        finally
        {
            CurrentRealm = previous;
        }
    }

    public ScriptValue Deserialize(StructuredData data, ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        var previous = CurrentRealm;
        CurrentRealm = this;
        try
        {
            return ToScriptValue(DeserializeValue(data));
        }
        finally
        {
            CurrentRealm = previous;
        }
    }

    /// <summary>The value of <paramref name="data"/> in this realm; a message port is a DataCloneError (no ports yet).</summary>
    private object DeserializeValue(StructuredData data) =>
        data.Ports.Count > 0
            ? throw CloneError("The own engine cannot receive message ports yet.")
            : Deserialize(data.Value, new Dictionary<object, object>(ReferenceEqualityComparer.Instance));

    private static DomException CloneError(string message) => new("DataCloneError", message);

    private object SerializeValue(object value, Dictionary<object, object> memo)
    {
        switch (value)
        {
            case null:
                return null!;
            case Undefined:
                return ClonedUndefined.Value;
            case bool or double or string or BigInteger:
                return value;
            case JsSymbol symbol:
                throw CloneError($"{symbol} could not be cloned.");
        }

        if (memo.TryGetValue(value, out var known))
        {
            return known;
        }

        switch (value)
        {
            case JsArrayBuffer { Shared: { } block }:
                if (!_options.CrossOriginIsolated)
                {
                    throw CloneError("SharedArrayBuffer transfer requires self.crossOriginIsolated.");
                }

                SharedBlocks.TryAdd(block.Data, block);
                return memo[value] = new ClonedArrayBuffer(block.Data, shared: true);
            case JsArrayBuffer buffer:
                return buffer.Detached
                    ? throw CloneError("An ArrayBuffer is detached and could not be cloned.")
                    : memo[value] = new ClonedArrayBuffer(buffer.Data.AsSpan(0, buffer.ByteLength).ToArray());
            case JsTypedArray array:
                if (array.IsOutOfBounds)
                {
                    throw CloneError("A typed array over a detached or too small buffer could not be cloned.");
                }

                var clonedBuffer = (ClonedArrayBuffer)SerializeValue(array.Buffer, memo);
                return memo[value] = new ClonedTypedArray(NameOf(array.Kind), clonedBuffer, array.ByteOffset, array.Length);
            case JsDate date:
                return memo[value] = new ClonedDate(date.Time);
            case JsRegExp regExp:
                return memo[value] = new ClonedRegExp(regExp.Source, regExp.Flags);
            case JsCollection { IsMap: true } map:
                var clonedMap = new ClonedMap();
                memo[value] = clonedMap;
                foreach (var (key, entry) in LiveEntries(map.Table))
                {
                    clonedMap.Entries.Add(new(SerializeValue(key, memo), SerializeValue(entry, memo)));
                }

                return clonedMap;
            case JsCollection set:
                var clonedSet = new ClonedSet();
                memo[value] = clonedSet;
                foreach (var (key, _) in LiveEntries(set.Table))
                {
                    clonedSet.Values.Add(SerializeValue(key, memo));
                }

                return clonedSet;
            case JsArray array:
                var clonedArray = new ClonedArray((long)LengthOf(array));
                memo[value] = clonedArray;
                AddEnumerableProperties(array, clonedArray.Properties, memo);
                return clonedArray;
            case JsObject plain when plain.GetType() == typeof(JsObject) && plain.Internal is null:
                var clonedObject = new ClonedObject();
                memo[value] = clonedObject;
                AddEnumerableProperties(plain, clonedObject.Properties, memo);
                return clonedObject;
            default:
                throw CloneError($"{ToDisplay(value)} could not be cloned.");
        }
    }

    private static IEnumerable<(object Key, object Value)> LiveEntries(OrderedTable table)
    {
        for (var i = 0; i < table.Keys.Count; i++)
        {
            if (!OrderedTable.IsRemoved(table.Keys[i]))
            {
                yield return (table.Keys[i], table.Values[i]);
            }
        }
    }

    /// <summary>The own enumerable string-keyed properties in order, read with [[Get]] as the structured clone does.</summary>
    private void AddEnumerableProperties(JsObject source, List<KeyValuePair<string, object?>> properties, Dictionary<object, object> memo)
    {
        foreach (var key in source.OwnKeys().ToList())
        {
            if (source.GetOwn(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
            {
                properties.Add(new(key, SerializeValue(Get(source, key), memo)));
            }
        }
    }

    private object Deserialize(object? value, Dictionary<object, object> memo)
    {
        switch (value)
        {
            case null:
                return null!;
            case ClonedUndefined:
                return Undefined.Value;
            case bool or double or string or BigInteger:
                return value;
        }

        if (memo.TryGetValue(value, out var known))
        {
            return known;
        }

        switch (value)
        {
            case ClonedArrayBuffer { Shared: true } shared:
                if (!_options.CrossOriginIsolated)
                {
                    throw CloneError("A SharedArrayBuffer cannot be received without self.crossOriginIsolated.");
                }

                var block = SharedBlocks.GetValue(shared.Data, data => new SharedBlock(data, data.Length, null));
                return memo[value] = new JsArrayBuffer(SharedArrayBufferPrototype, block);
            case ClonedArrayBuffer copy:
                var buffer = new JsArrayBuffer(ArrayBufferPrototype, copy.Data.Length, null);
                copy.Data.CopyTo(buffer.Data, 0);
                return memo[value] = buffer;
            case ClonedTypedArray typed:
                var kind = Enum.Parse<ElementKind>(typed.Type[..^"Array".Length]);
                var arrayBuffer = (JsArrayBuffer)Deserialize(typed.Buffer, memo);
                return memo[value] = new JsTypedArray(_typedArrays[kind].Prototype, kind, arrayBuffer, (int)typed.ByteOffset, (int)typed.Length);
            case ClonedDate date:
                return memo[value] = new JsDate(DatePrototype, date.Time);
            case ClonedRegExp regExp:
                return memo[value] = RegExpConstructor.Construct([regExp.Source, regExp.Flags], RegExpConstructor);
            case ClonedMap clonedMap:
                var map = new JsCollection(MapPrototype, isMap: true);
                memo[value] = map;
                foreach (var entry in clonedMap.Entries)
                {
                    map.Table.Set(OrderedTable.Normalize(Deserialize(entry.Key, memo)), Deserialize(entry.Value, memo));
                }

                return map;
            case ClonedSet clonedSet:
                var set = new JsCollection(SetObjectPrototype, isMap: false);
                memo[value] = set;
                foreach (var item in clonedSet.Values)
                {
                    var key = OrderedTable.Normalize(Deserialize(item, memo));
                    set.Table.Set(key, key);
                }

                return set;
            case ClonedArray clonedArray:
                var array = new JsArray(ArrayPrototype);
                memo[value] = array;
                array.Set("length", (double)clonedArray.Length, array);
                foreach (var (key, item) in clonedArray.Properties)
                {
                    array.DefineOwn(key, new PropertySlot(Deserialize(item, memo), PropertyFlags.All));
                }

                return array;
            case ClonedObject clonedObject:
                var obj = new JsObject(ObjectPrototype);
                memo[value] = obj;
                foreach (var (key, item) in clonedObject.Properties)
                {
                    obj.DefineOwn(key, new PropertySlot(Deserialize(item, memo), PropertyFlags.All));
                }

                return obj;
            default:
                throw CloneError($"The own engine cannot receive a {value.GetType().Name} yet.");
        }
    }

    /// <summary>A <see cref="ScriptArgument"/> as a value of this realm: a handle's object, JSON text or an unserializable value.</summary>
    private object FromArgument(ScriptArgument argument)
    {
        if (argument.ObjectId is { } id)
        {
            return _handles.TryGetValue(id, out var target) ? target : throw CloneError($"No remote object {id} in this realm.");
        }

        if (argument.Unserializable is { } text)
        {
            return text switch
            {
                "NaN" => double.NaN,
                "Infinity" => double.PositiveInfinity,
                "-Infinity" => double.NegativeInfinity,
                "-0" => -0.0,
                _ when text.EndsWith('n') => BigInteger.Parse(text[..^1], CultureInfo.InvariantCulture),
                _ => throw CloneError($"Unknown value {text}."),
            };
        }

        if (argument.Json is not { } json)
        {
            return Undefined.Value;
        }

        using var document = JsonDocument.Parse(json);
        return FromJson(document.RootElement);
    }

    private object FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return element.GetString()!;
            case JsonValueKind.Number:
                return element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Array:
                var array = new JsArray(ArrayPrototype);
                array.Items.AddRange(element.EnumerateArray().Select(FromJson));
                return array;
            case JsonValueKind.Object:
                var obj = new JsObject(ObjectPrototype);
                foreach (var property in element.EnumerateObject())
                {
                    obj.DefineOwn(property.Name, new PropertySlot(FromJson(property.Value), PropertyFlags.All));
                }

                return obj;
            default:
                return null!;
        }
    }

    /// <summary>A value for a tool: a primitive as JSON (or unserializable text), an object or a symbol as a new handle.</summary>
    private ScriptValue ToScriptValue(object value)
    {
        switch (value)
        {
            case Undefined:
                return new ScriptValue("undefined");
            case null:
                return new ScriptValue("object", "null", Json: "null");
            case bool b:
                return new ScriptValue("boolean", Json: b ? "true" : "false");
            case double d:
                return double.IsNaN(d) || double.IsInfinity(d) || (d == 0 && double.IsNegative(d))
                    ? new ScriptValue("number", Unserializable: NumberToString(d) is var s && s == "0" ? "-0" : NumberToString(d))
                    : new ScriptValue("number", Json: NumberToString(d));
            case string text:
                return new ScriptValue("string", Json: JsonSerializer.Serialize(text));
            case BigInteger big:
                return new ScriptValue("bigint", Unserializable: big.ToString(CultureInfo.InvariantCulture) + "n");
        }

        var id = "il-" + (++_nextHandle).ToString(CultureInfo.InvariantCulture);
        _handles[id] = value;
        return value switch
        {
            JsSymbol symbol => new ScriptValue("symbol", Description: symbol.ToString(), ObjectId: id),
            JsFunction => new ScriptValue("function", ObjectId: id),
            JsArray => new ScriptValue("object", "array", "Array", ObjectId: id),
            _ => new ScriptValue("object", ObjectId: id),
        };
    }
}
