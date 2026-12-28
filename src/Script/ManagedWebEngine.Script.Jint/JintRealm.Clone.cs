using System.Numerics;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The structured clone (HTML StructuredSerializeWithTransfer and StructuredDeserialize) between this realm and the neutral
/// <see cref="StructuredData"/>. The constructors it recreates values with are the realm's own, taken before any page script
/// ran, so a script that replaces a global (<c>Map = ...</c>) does not change what arrives.
/// </summary>
internal sealed partial class JintRealm
{
    private static readonly string[] TypedArrayNames =
    [
        "Int8Array", "Uint8Array", "Uint8ClampedArray", "Int16Array", "Uint16Array", "Int32Array", "Uint32Array", "Float16Array",
        "Float32Array", "Float64Array", "BigInt64Array", "BigUint64Array",
    ];

    private readonly Dictionary<string, ObjectInstance> _constructors = new(StringComparer.Ordinal);
    private JsValue _transferBuffer = JsValue.Undefined;
    private JsValue _mapSet = JsValue.Undefined;
    private JsValue _setAdd = JsValue.Undefined;
    private JsValue _setPrototypeOf = JsValue.Undefined;

    /// <summary>Takes the realm's own constructors and methods the clone uses; called before any page script runs.</summary>
    private void CaptureCloneIntrinsics()
    {
        // SharedArrayBuffer is taken before a realm that is not cross-origin isolated loses it from its global.
        foreach (var name in TypedArrayNames.Concat(["Date", "RegExp", "Map", "Set", "ArrayBuffer", "SharedArrayBuffer", "Array", "Object"]))
        {
            if (_engine.Global.Get(name) is ObjectInstance constructor)
            {
                _constructors[name] = constructor;
            }
        }

        _transferBuffer = ((ObjectInstance)_constructors["ArrayBuffer"].Get("prototype")).Get("transfer");
        _mapSet = ((ObjectInstance)_constructors["Map"].Get("prototype")).Get("set");
        _setAdd = ((ObjectInstance)_constructors["Set"].Get("prototype")).Get("add");
        _setPrototypeOf = _constructors["Object"].Get("setPrototypeOf");
    }

    public StructuredData Serialize(ScriptArgument value, IReadOnlyList<ScriptArgument>? transfer = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        _engine.Constraints.Reset();
        return SerializeValue(FromArgument(value), transfer?.Select(FromArgument).ToArray() ?? []);
    }

    public ScriptValue Deserialize(StructuredData data, ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        _engine.Constraints.Reset();
        return Describe(DeserializeValue(data, out _), options.ReturnByValue, options.ObjectGroup);
    }

    /// <summary>
    /// The structured clone of <paramref name="value"/>; the ArrayBuffers of <paramref name="transfer"/> are detached
    /// afterwards, its message ports go into <see cref="StructuredData.Ports"/>. Throws a DataCloneError
    /// <see cref="DomException"/> before anything is detached.
    /// </summary>
    internal StructuredData SerializeValue(JsValue value, IReadOnlyList<JsValue> transfer)
    {
        var memo = new Dictionary<ObjectInstance, object>(ReferenceEqualityComparer.Instance);
        var buffers = new List<ObjectInstance>();
        var ports = new List<IScriptMessagePort>();
        var streams = new List<(ObjectInstance Stream, ClonedStream Cloned)>();
        foreach (var item in transfer)
        {
            if (item is JsArrayBuffer buffer)
            {
                if (buffers.Contains(buffer))
                {
                    throw CloneError("An ArrayBuffer is listed more than once in the transfer list.");
                }

                if (IsDetached(buffer))
                {
                    throw CloneError("An ArrayBuffer in the transfer list is detached.");
                }

                buffers.Add(buffer);
            }
            else if (item is ObjectInstance candidate && _messaging?.PortOf(candidate) is { } port)
            {
                if (ports.Contains(port))
                {
                    throw CloneError("A MessagePort is listed more than once in the transfer list.");
                }

                ports.Add(port);
                memo[candidate] = port;
            }
            else if (item is ObjectInstance stream && _streams?.TransferKind(stream) is { } kind)
            {
                // A ReadableStream, WritableStream or TransformStream (Streams Standard, #1430): checked here, transferred
                // only once the value is serialized (below), so a failed clone leaves the stream as it was.
                if (memo.ContainsKey(stream))
                {
                    throw CloneError("A stream is listed more than once in the transfer list.");
                }

                var cloned = new ClonedStream(kind);
                streams.Add((stream, cloned));
                memo[stream] = cloned;
            }
            else
            {
                throw CloneError("A value in the transfer list is neither an ArrayBuffer, a MessagePort nor a stream.");
            }
        }

        var root = Write(value, memo);
        foreach (var buffer in buffers)
        {
            _engine.Call(_transferBuffer, buffer, []);
        }

        // Each stream travels as the other end of a message channel it is piped through here (two for a TransformStream),
        // and comes back as a stream on that port in the other realm.
        foreach (var (stream, cloned) in streams)
        {
            var (port, writablePort) = _streams!.Transfer(stream);
            cloned.Port = port is ObjectInstance portObject ? _messaging?.PortOf(portObject) : null;
            cloned.WritablePort = writablePort is ObjectInstance writableObject ? _messaging?.PortOf(writableObject) : null;
        }

        return new StructuredData(root, ports);
    }

    /// <summary>The value of <paramref name="data"/> in this realm, and its transferred ports as MessagePort objects.</summary>
    /// <summary>The message ports of <paramref name="transfer"/> leave this realm (#1511, an AudioWorkletNode's processor port).</summary>
    internal void DetachPorts(IReadOnlyList<JsValue> transfer)
    {
        foreach (var item in transfer)
        {
            if (item is ObjectInstance port)
            {
                _messaging?.Detach(port);
            }
        }
    }

    internal JsValue DeserializeValue(StructuredData data, out JsValue[] ports)
    {
        var memo = new Dictionary<object, JsValue>(ReferenceEqualityComparer.Instance);
        ports = new JsValue[data.Ports.Count];
        for (var i = 0; i < ports.Length; i++)
        {
            ports[i] = memo[data.Ports[i]] = _messaging?.CreatePort(data.Ports[i])
                ?? throw CloneError("This realm cannot receive message ports.");
        }

        return Read(data.Value, memo);
    }

    private object? Write(JsValue value, Dictionary<ObjectInstance, object> memo)
    {
        if (value.IsUndefined())
        {
            return ClonedUndefined.Value;
        }

        if (value.IsNull())
        {
            return null;
        }

        if (value.IsBoolean())
        {
            return value.AsBoolean();
        }

        if (value.IsNumber())
        {
            return value.AsNumber();
        }

        if (value.IsString())
        {
            return value.ToString();
        }

        if (value is JsBigInt bigInt)
        {
            return (BigInteger)bigInt.ToObject();
        }

        if (value is not ObjectInstance obj)
        {
            throw CloneError(value.IsSymbol() ? "A symbol could not be cloned." : "The value could not be cloned.");
        }

        if (memo.TryGetValue(obj, out var seen))
        {
            return seen;
        }

        if (obj.GetType() == typeof(JsObject) && _crypto?.Serialize(obj, item => Write(item, memo)) is { } cryptoKey)
        {
            return memo[obj] = cryptoKey;
        }

        // A WebAssembly.Module (#1253): the compiled module itself, shared with the realm that receives it. A shared
        // WebAssembly.Memory (#1312): the memory itself, posted only as a SharedArrayBuffer is.
        switch (obj.GetType() == typeof(JsObject) ? _wasm?.CloneOf(obj) : null)
        {
            case IWasmModule module:
                return memo[obj] = new ClonedWasmModule(module);
            case IWasmMemory memory:
                return _crossOriginIsolated
                    ? memo[obj] = new ClonedWasmMemory(memory)
                    : throw CloneError("A shared WebAssembly.Memory can only be posted with self.crossOriginIsolated.");
        }

        switch (obj)
        {
            case JsDate date:
                return memo[obj] = new ClonedDate(date.DateValue);

            case JsRegExp regExp:
                return memo[obj] = new ClonedRegExp(regExp.Source, regExp.Flags);

            case JsArrayBuffer shared when JintSharedBuffers.IsShared(shared):
                // As Chrome: only a cross-origin isolated realm may post a SharedArrayBuffer; its memory itself goes along.
                return _crossOriginIsolated
                    ? memo[obj] = new ClonedArrayBuffer(JintSharedBuffers.Bytes(shared), shared: true)
                    : throw CloneError("SharedArrayBuffer transfer requires self.crossOriginIsolated.");

            case JsArrayBuffer buffer:
                if (IsDetached(buffer))
                {
                    throw CloneError("A detached ArrayBuffer could not be cloned.");
                }

                return memo[obj] = new ClonedArrayBuffer(ReadBytes(buffer));

            case JsTypedArray typed:
            {
                var name = TypedArrayNames.FirstOrDefault(n => _constructors.TryGetValue(n, out var c) && c.Get("prototype") == typed.Prototype)
                           ?? throw CloneError("A typed array of an unknown type could not be cloned.");
                var buffer = (ClonedArrayBuffer)Write(typed.Get("buffer"), memo)!;
                return memo[obj] = new ClonedTypedArray(name, buffer, (long)TypeConverter.ToNumber(typed.Get("byteOffset")), typed.Length);
            }

            case JsMap map:
            {
                var clone = new ClonedMap();
                memo[obj] = clone;
                foreach (var (key, entry) in map.ToList())
                {
                    clone.Entries.Add(new KeyValuePair<object?, object?>(Write(key, memo), Write(entry, memo)));
                }

                return clone;
            }

            case JsSet set:
            {
                var clone = new ClonedSet();
                memo[obj] = clone;
                var values = new List<JsValue>();
                using (var enumerator = set.GetEnumerator())
                {
                    while (enumerator.MoveNext())
                    {
                        values.Add(enumerator.Current);
                    }
                }

                foreach (var item in values)
                {
                    clone.Values.Add(Write(item, memo));
                }

                return clone;
            }

            case JsArray array:
            {
                var clone = new ClonedArray((long)TypeConverter.ToNumber(array.Get("length")));
                memo[obj] = clone;
                WriteProperties(array, clone.Properties, memo);
                return clone;
            }

            case JsObject stream when _streams?.IsStreamObject(stream) == true:
                // The streams' objects are platform objects that are not serializable; a stream only travels transferred.
                throw CloneError($"{ClassName(obj)} object could not be cloned.");

            case JsObject plain when plain.GetType() == typeof(JsObject):
            {
                var clone = new ClonedObject();
                memo[obj] = clone;
                WriteProperties(plain, clone.Properties, memo);
                return clone;
            }

            default:
                throw CloneError(obj is global::Jint.Native.Function.Function
                    ? "A function could not be cloned."
                    : $"{ClassName(obj)} object could not be cloned.");
        }
    }

    /// <summary>The own enumerable string-keyed properties, in order, each read once (getters run).</summary>
    private void WriteProperties(ObjectInstance obj, List<KeyValuePair<string, object?>> properties, Dictionary<ObjectInstance, object> memo)
    {
        foreach (var key in obj.GetOwnPropertyKeys(Types.String))
        {
            if ((obj is not JsArray || key.ToString() != "length") && obj.GetOwnProperty(key).Enumerable)
            {
                properties.Add(new KeyValuePair<string, object?>(key.ToString(), Write(obj.Get(key), memo)));
            }
        }
    }

    private JsValue Read(object? value, Dictionary<object, JsValue> memo)
    {
        switch (value)
        {
            case null:
                return JsValue.Null;
            case ClonedUndefined:
                return JsValue.Undefined;
            case bool b:
                return b ? JsBoolean.True : JsBoolean.False;
            case double d:
                return JsNumber.Create(d);
            case string s:
                return new JsString(s);
            case BigInteger big:
                return new JsBigInt(big);
        }

        if (memo.TryGetValue(value, out var seen))
        {
            return seen;
        }

        switch (value)
        {
            case ClonedDate date:
                return memo[value] = _engine.Construct(_constructors["Date"], JsNumber.Create(date.Time));

            case ClonedRegExp regExp:
                return memo[value] = _engine.Construct(_constructors["RegExp"], new JsString(regExp.Source), new JsString(regExp.Flags));

            case ClonedArrayBuffer { Shared: true } shared:
                return memo[value] = _crossOriginIsolated
                    ? CreateSharedBuffer(shared.Data)
                    : throw CloneError("A SharedArrayBuffer cannot be received without self.crossOriginIsolated.");

            case ClonedArrayBuffer buffer:
                return memo[value] = CreateBuffer(buffer.Data);

            case ClonedTypedArray typed:
            {
                var buffer = Read(typed.Buffer, memo);
                return memo[value] = _engine.Construct(_constructors[typed.Type], buffer, JsNumber.Create(typed.ByteOffset),
                    JsNumber.Create(typed.Length));
            }

            case ClonedMap map:
            {
                var result = _engine.Construct(_constructors["Map"]);
                memo[value] = result;
                foreach (var (key, entry) in map.Entries)
                {
                    _engine.Call(_mapSet, result, [Read(key, memo), Read(entry, memo)]);
                }

                return result;
            }

            case ClonedSet set:
            {
                var result = _engine.Construct(_constructors["Set"]);
                memo[value] = result;
                foreach (var item in set.Values)
                {
                    _engine.Call(_setAdd, result, [Read(item, memo)]);
                }

                return result;
            }

            case ClonedArray array:
            {
                var result = _engine.Construct(_constructors["Array"]);
                memo[value] = result;
                result.Set("length", JsNumber.Create(array.Length));
                ReadProperties(result, array.Properties, memo);
                return result;
            }

            case ClonedCryptoKey cryptoKey:
                return memo[value] = _crypto?.Deserialize(cryptoKey, item => Read(item, memo)) ?? throw CloneError("A CryptoKey could not be recreated.");

            case ClonedStream stream:
                if (_streams is null || _messaging is null || stream.Port is null)
                {
                    throw CloneError("A stream could not be recreated.");
                }

                return memo[value] = _streams.Receive(stream.Kind, _messaging.CreatePort(stream.Port),
                    stream.WritablePort is { } writable ? _messaging.CreatePort(writable) : JsValue.Undefined);

            case ClonedWasmModule wasmModule:
                return memo[value] = _wasm?.WrapModule(wasmModule.Module) ?? throw CloneError("A WebAssembly.Module could not be recreated.");

            case ClonedWasmMemory wasmMemory:
                return memo[value] = !_crossOriginIsolated
                    ? throw CloneError("A shared WebAssembly.Memory cannot be received without self.crossOriginIsolated.")
                    : _wasm?.WrapMemory(wasmMemory.Memory) ?? throw CloneError("A WebAssembly.Memory could not be recreated.");

            case ClonedObject plain:
            {
                var result = new JsObject(_engine);
                memo[value] = result;
                ReadProperties(result, plain.Properties, memo);
                return result;
            }

            default:
                throw CloneError($"A value of type {value.GetType().Name} could not be recreated.");
        }
    }

    private void ReadProperties(ObjectInstance target, List<KeyValuePair<string, object?>> properties, Dictionary<object, JsValue> memo)
    {
        foreach (var (key, item) in properties)
        {
            target.DefineOwnProperty(key, new PropertyDescriptor(Read(item, memo), writable: true, enumerable: true, configurable: true));
        }
    }

    /// <summary>The realm's own constructor <paramref name="name"/> (Date, ArrayBuffer, Uint8Array, ...), taken before any page script ran.</summary>
    internal ObjectInstance Constructor(string name) => _constructors[name];

    internal bool IsDetached(ObjectInstance buffer) => TypeConverter.ToBoolean(buffer.Get("detached"));

    internal byte[] ReadBytes(ObjectInstance buffer)
    {
        var view = (JsTypedArray)_engine.Construct(_constructors["Uint8Array"], buffer);
        var bytes = new byte[view.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)view[i].AsNumber();
        }

        return bytes;
    }

    /// <summary>A SharedArrayBuffer of this realm over <paramref name="data"/>, the memory of one in another realm.</summary>
    private ObjectInstance CreateSharedBuffer(byte[] data) => CreateSharedBuffer(data, (uint)data.Length, null);

    /// <summary>A SharedArrayBuffer of this realm over the first <paramref name="length"/> bytes of <paramref name="data"/>, a shared WebAssembly memory's.</summary>
    private ObjectInstance CreateSharedBuffer(byte[] data, uint length, uint maxLength) => CreateSharedBuffer(data, length, (uint?)maxLength);

    private ObjectInstance CreateSharedBuffer(byte[] data, uint length, uint? maxLength)
    {
        var buffer = JintSharedBuffers.Create(_engine, data, length, maxLength);
        _engine.Call(_setPrototypeOf, JsValue.Undefined, [buffer, _constructors["SharedArrayBuffer"].Get("prototype")]);
        return buffer;
    }

    internal ObjectInstance CreateBuffer(byte[] data)
    {
        var buffer = _engine.Construct(_constructors["ArrayBuffer"], JsNumber.Create(data.Length));
        var view = (JsTypedArray)_engine.Construct(_constructors["Uint8Array"], buffer);
        for (var i = 0; i < data.Length; i++)
        {
            view[i] = JsNumber.Create(data[i]);
        }

        return buffer;
    }

    internal string ClassName(ObjectInstance obj) =>
        obj.Get(((ObjectInstance)_engine.GetValue("Symbol")).Get("toStringTag")) is JsString tag ? $"A {tag}" : "This";

    private static DomException CloneError(string message) => new("DataCloneError", message);
}
