using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Wasm;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The structured clone (HTML StructuredSerializeWithTransfer and StructuredDeserialize, #1469) and the handles of remote
/// objects it takes its values by: primitives, plain objects, arrays, Date, RegExp, Map, Set, ArrayBuffer (copied, or
/// moved and detached when in the transfer list), typed arrays and SharedArrayBuffer, also with cycles. A
/// SharedArrayBuffer travels as its memory itself (<see cref="ClonedArrayBuffer.Shared"/>), only from and into a cross-origin
/// isolated realm, as in Chrome; every realm that receives the same memory gets the same <see cref="SharedBlock"/>, so
/// Atomics.wait and notify meet across realms and threads. Transferred message ports and streams (#1640, piped through a
/// message channel as in Jint) travel too. Anything else (functions, symbols, proxies, other host objects) is a
/// DataCloneError. The handles are the tool values' (Realm.Values.cs, #1473).
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The shared memory by its bytes, so a SharedArrayBuffer received by another realm has the same block.</summary>
    private static readonly ConditionalWeakTable<byte[], SharedBlock> SharedBlocks = new();

    /// <summary>The block of shared memory over <paramref name="data"/>, made by <paramref name="create"/> the first time in the process.</summary>
    public static SharedBlock SharedBlockOf(byte[] data, Func<byte[], SharedBlock> create) => SharedBlocks.GetValue(data, key => create(key));

    /// <summary>
    /// The block each serialized SharedArrayBuffer was sent with, so the receiver gets the sender's own length: the buffer of a
    /// shared WebAssembly memory that grew is a block of its own (longer than the memory's first one) over the same bytes, lock
    /// and waiters (#1572).
    /// </summary>
    private static readonly ConditionalWeakTable<ClonedArrayBuffer, SharedBlock> SentSharedBlocks = new();

    public StructuredData Serialize(ScriptArgument value, IReadOnlyList<ScriptArgument>? transfer = null)
    {
        var previous = CurrentRealm;
        CurrentRealm = this;
        try
        {
            return SerializeWithTransfer(CloneArgument(value), [.. (transfer ?? []).Select(CloneArgument)]);
        }
        finally
        {
            CurrentRealm = previous;
        }
    }

    /// <summary>The messaging bindings of a realm with a document: its MessagePort objects and their host ports (#1493).</summary>
    public Bindings.MessagingBindings? Messaging { get; private set; }

    /// <summary>
    /// StructuredSerializeWithTransfer of a value of this realm: the ArrayBuffers of <paramref name="transfer"/> move into
    /// the clone and are detached here, its MessagePorts go into <see cref="StructuredData.Ports"/> (#1493). Throws a
    /// DataCloneError before anything is detached.
    /// </summary>
    public StructuredData SerializeWithTransfer(object value, IReadOnlyList<object> transfer)
    {
        var buffers = new List<JsArrayBuffer>();
        var ports = new List<IScriptMessagePort>();
        var streams = new List<(JsObject Stream, ClonedStream Cloned)>();
        var memo = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        foreach (var entry in transfer)
        {
            if (Messaging?.PortOf(entry) is { } port)
            {
                if (ports.Contains(port))
                {
                    throw CloneError("A MessagePort is listed more than once in the transfer list.");
                }

                ports.Add(port);
                memo[entry] = port;
                continue;
            }

            if (entry is JsObject stream && _streams is not null
                && Operations.Call(Get(_streams, "transferKind"), _streams, [stream], "transferKind") is string kind)
            {
                // A ReadableStream, WritableStream or TransformStream (Streams Standard, #1640, as in Jint): checked here,
                // transferred only once the value is serialized (below), so a failed clone leaves the stream as it was.
                if (memo.ContainsKey(stream))
                {
                    throw CloneError("A stream is listed more than once in the transfer list.");
                }

                var cloned = new ClonedStream(kind);
                streams.Add((stream, cloned));
                memo[stream] = cloned;
                continue;
            }

            if (entry is not JsArrayBuffer { Shared: null, Detached: false } buffer || buffers.Contains(buffer))
            {
                throw CloneError("Only distinct ArrayBuffers that are not detached, MessagePorts and streams can be transferred by the own engine.");
            }

            buffers.Add(buffer);
        }

        foreach (var buffer in buffers)
        {
            memo[buffer] = new ClonedArrayBuffer(buffer.Data.AsSpan(0, buffer.ByteLength).ToArray());
        }

        var data = new StructuredData(SerializeValue(value, memo), ports);
        foreach (var buffer in buffers)
        {
            buffer.Detach();
        }

        // Each stream travels as the other end of a message channel it is piped through here (two for a TransformStream),
        // and comes back as a stream on that port in the other realm.
        foreach (var (stream, cloned) in streams)
        {
            var pair = Operations.Call(Get(_streams!, "transfer"), _streams!, [stream], "transfer");
            cloned.Port = Messaging?.PortOf(Get(pair, "port"));
            cloned.WritablePort = Messaging?.PortOf(Get(pair, "writablePort"));
        }

        return data;
    }

    /// <summary>The value of <paramref name="data"/> in this realm, and its transferred ports as MessagePort objects.</summary>
    public object DeserializeValue(StructuredData data, out object[] ports)
    {
        var memo = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        ports = new object[data.Ports.Count];
        for (var i = 0; i < ports.Length; i++)
        {
            ports[i] = memo[data.Ports[i]] = Messaging?.CreatePort(data.Ports[i]) ?? throw CloneError("This realm cannot receive message ports.");
        }

        return Deserialize(data.Value, memo);
    }

    /// <summary>The messaging bindings of a realm with a document or of a worker's global scope, installed after the network bindings (#1493).</summary>
    public void InstallMessaging() => Messaging = new Bindings.MessagingBindings(this, Bindings!, _options.Worker);

    public ScriptValue Deserialize(StructuredData data, ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        var previous = CurrentRealm;
        CurrentRealm = this;
        try
        {
            return Describe(DeserializeValue(data), options.ReturnByValue, options.ObjectGroup);
        }
        finally
        {
            CurrentRealm = previous;
        }
    }

    /// <summary>
    /// The structured clone of a value of this realm with no transfer list (IndexedDB's values, #1493): the
    /// same graph <see cref="Serialize"/> makes, so <see cref="Jint.StructuredDataCodec"/> stores it in the bytes Jint stores.
    /// </summary>
    public StructuredData SerializeValue(object value) => SerializeWithTransfer(value, []);

    /// <summary>The value of <paramref name="data"/> in this realm; its transferred ports become MessagePort objects.</summary>
    public object DeserializeValue(StructuredData data) => DeserializeValue(data, out _);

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

        // A WebAssembly.Module: the compiled module itself, shared with the realm that receives it. A shared WebAssembly.Memory:
        // the memory itself, posted only as a SharedArrayBuffer is (#1572, as Jint's).
        switch (value is JsObject wasmObject ? _wasm?.CloneOf(wasmObject) : null)
        {
            case IWasmModule module:
                return memo[value] = new ClonedWasmModule(module);
            case IWasmMemory memory:
                return _options.CrossOriginIsolated
                    ? memo[value] = new ClonedWasmMemory(memory)
                    : throw CloneError("A shared WebAssembly.Memory can only be posted with self.crossOriginIsolated.");
        }

        switch (value)
        {
            case JsArrayBuffer { Shared: { } block }:
                if (!_options.CrossOriginIsolated)
                {
                    throw CloneError("SharedArrayBuffer transfer requires self.crossOriginIsolated.");
                }

                SharedBlocks.TryAdd(block.Data, block);
                var clonedShared = new ClonedArrayBuffer(block.Data, shared: true);
                SentSharedBlocks.Add(clonedShared, block);
                return memo[value] = clonedShared;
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
            case JsObject stream when _streams is not null
                && Operations.ToBoolean(Operations.Call(Get(_streams, "isStreamObject"), _streams, [stream], "isStreamObject")):
                // The streams' objects are platform objects that are not serializable; a stream only travels transferred.
                throw CloneError($"{ToDisplay(value)} could not be cloned.");
            case JsObject key when key.GetType() == typeof(JsObject) && Crypto?.Serialize(key, item => SerializeValue(item, memo)) is { } cryptoKey:
                // A CryptoKey (#1494): its type, extractable, algorithm, usages and material.
                return memo[value] = cryptoKey;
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
            case ClonedWasmModule wasmModule:
                return memo[value] = WasmApi?.WrapModule(wasmModule.Module) ?? throw CloneError("A WebAssembly.Module could not be recreated.");
            case ClonedWasmMemory wasmMemory:
                return memo[value] = !_options.CrossOriginIsolated
                    ? throw CloneError("A shared WebAssembly.Memory cannot be received without self.crossOriginIsolated.")
                    : WasmApi?.WrapMemory(wasmMemory.Memory) ?? throw CloneError("A WebAssembly.Memory could not be recreated.");
            case ClonedArrayBuffer { Shared: true } shared:
                if (!_options.CrossOriginIsolated)
                {
                    throw CloneError("A SharedArrayBuffer cannot be received without self.crossOriginIsolated.");
                }

                var block = SentSharedBlocks.TryGetValue(shared, out var sent)
                    ? sent
                    : SharedBlocks.GetValue(shared.Data, data => new SharedBlock(data, data.Length, null));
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
            case ClonedCryptoKey cryptoKey:
                return memo[value] = Crypto?.Deserialize(cryptoKey, item => Deserialize(item, memo)) ?? throw CloneError("A CryptoKey could not be recreated.");
            case ClonedStream stream:
                if (_streams is null || Messaging is null || stream.Port is null)
                {
                    throw CloneError("A stream could not be recreated.");
                }

                return memo[value] = Operations.Call(Get(_streams, "receive"), _streams,
                    [stream.Kind, Messaging.CreatePort(stream.Port), stream.WritablePort is { } writable ? Messaging.CreatePort(writable) : Undefined.Value], "receive");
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

    /// <summary>
    /// A <see cref="ScriptArgument"/> of the structured clone as a value of this realm: a handle's object, JSON text or an
    /// unserializable value; anything it cannot take is a DataCloneError (never a script exception: no script runs).
    /// </summary>
    private object CloneArgument(ScriptArgument argument)
    {
        if (argument.ObjectId is { } id)
        {
            return _handles.TryGetValue(id, out var target) ? target.Value : throw CloneError($"No remote object {id} in this realm.");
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
}
