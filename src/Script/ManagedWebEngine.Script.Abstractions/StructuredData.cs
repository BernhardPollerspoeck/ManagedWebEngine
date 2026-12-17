using System.Numerics;

namespace ManagedWebEngine.Script;

/// <summary>
/// A script value serialized by the structured clone algorithm (HTML StructuredSerializeWithTransfer), free of any realm:
/// <see cref="IScriptRealm.Serialize"/> makes it, <see cref="IScriptRealm.Deserialize"/> (or a message callback) recreates it
/// in another realm, also on another thread. <see cref="Value"/> is null (script <c>null</c>), <see cref="ClonedUndefined"/>,
/// a <see cref="bool"/>, a <see cref="double"/>, a <see cref="string"/>, a <see cref="BigInteger"/>, one of the Cloned*
/// classes or an <see cref="IScriptMessagePort"/> of <see cref="Ports"/>. An object that occurs twice (or in a cycle) is the
/// same instance in the graph, and comes back as one object. <see cref="Ports"/> are the transferred message ports, in the
/// order of the transfer list. Once made, the data is not changed; it may be read from any thread.
/// </summary>
public sealed class StructuredData(object? value, IReadOnlyList<IScriptMessagePort> ports)
{
    public object? Value { get; } = value;

    public IReadOnlyList<IScriptMessagePort> Ports { get; } = ports;
}

/// <summary>Script <c>undefined</c> in a <see cref="StructuredData"/> graph.</summary>
public sealed class ClonedUndefined
{
    public static ClonedUndefined Value { get; } = new();

    private ClonedUndefined()
    {
    }
}

/// <summary>A plain object: its own enumerable string-keyed properties in order.</summary>
public sealed class ClonedObject
{
    public List<KeyValuePair<string, object?>> Properties { get; } = [];
}

/// <summary>An array: its length and its own enumerable string-keyed properties in order (indices included, holes left out).</summary>
public sealed class ClonedArray(long length)
{
    public long Length { get; } = length;

    public List<KeyValuePair<string, object?>> Properties { get; } = [];
}

/// <summary>
/// A transferred ReadableStream, WritableStream or TransformStream (<see cref="Kind"/> "readable", "writable" or
/// "transform"): the realm that receives it recreates the stream on <see cref="Port"/>, over which the original stream's
/// chunks travel (Streams Standard, cross-realm transform). A TransformStream's readable side travels on
/// <see cref="Port"/>, its writable side on <see cref="WritablePort"/>. These ports are the stream's own: they are not in
/// <see cref="StructuredData.Ports"/>, so scripts never see them. The serializing realm sets them once the rest of the
/// value has been serialized (the stream is transferred only then).
/// </summary>
public sealed class ClonedStream(string kind)
{
    public string Kind { get; } = kind;

    public IScriptMessagePort? Port { get; set; }

    /// <summary>The port of a TransformStream's writable side; null for the other kinds.</summary>
    public IScriptMessagePort? WritablePort { get; set; }
}

/// <summary>A Date: its time value (ms since the epoch, NaN for an invalid date).</summary>
public sealed class ClonedDate(double time)
{
    public double Time { get; } = time;
}

/// <summary>A RegExp: its source and flags (lastIndex is not kept).</summary>
public sealed class ClonedRegExp(string source, string flags)
{
    public string Source { get; } = source;

    public string Flags { get; } = flags;
}

/// <summary>A Map: its entries in insertion order.</summary>
public sealed class ClonedMap
{
    public List<KeyValuePair<object?, object?>> Entries { get; } = [];
}

/// <summary>A Set: its values in insertion order.</summary>
public sealed class ClonedSet
{
    public List<object?> Values { get; } = [];
}

/// <summary>
/// An ArrayBuffer: a copy of its bytes (or, transferred, the bytes it held before it was detached). A SharedArrayBuffer
/// (<see cref="Shared"/>, only from and into cross-origin isolated realms): <see cref="Data"/> is its memory itself, not a
/// copy, so the realm that deserializes it works on the same bytes, also on another thread.
/// </summary>
public sealed class ClonedArrayBuffer(byte[] data, bool shared = false)
{
    public byte[] Data { get; } = data;

    public bool Shared { get; } = shared;
}

/// <summary>
/// A typed array: its type (the constructor's name, for example <c>Uint8Array</c> or <c>Float64Array</c>), its buffer, and
/// the byte offset and length (in elements) of the view.
/// </summary>
public sealed class ClonedTypedArray(string type, ClonedArrayBuffer buffer, long byteOffset, long length)
{
    public string Type { get; } = type;

    public ClonedArrayBuffer Buffer { get; } = buffer;

    public long ByteOffset { get; } = byteOffset;

    public long Length { get; } = length;
}

/// <summary>
/// A Web Crypto CryptoKey: its type (<c>secret</c>, <c>public</c> or <c>private</c>), whether it is extractable, its
/// algorithm (a graph value, usually a <see cref="ClonedObject"/>), its usages and its key material: the raw bytes of a
/// secret key, the SubjectPublicKeyInfo of a public key or the PKCS #8 of a private key.
/// </summary>
public sealed class ClonedCryptoKey(string type, bool extractable, object? algorithm, IReadOnlyList<string> usages, byte[] data)
{
    public string Type { get; } = type;

    public bool Extractable { get; } = extractable;

    public object? Algorithm { get; } = algorithm;

    public IReadOnlyList<string> Usages { get; } = usages;

    public byte[] Data { get; } = data;
}

/// <summary>
/// A <c>WebAssembly.Module</c> (#1253): the compiled module itself, which is immutable and shared by the realms it is posted
/// to (a worker instantiates the same module without compiling it again). It never leaves the process: storing it fails.
/// </summary>
public sealed class ClonedWasmModule(ManagedWebEngine.Wasm.IWasmModule module)
{
    public ManagedWebEngine.Wasm.IWasmModule Module { get; } = module;
}

/// <summary>
/// A shared <c>WebAssembly.Memory</c> (#1312): the memory itself, which the realm that receives it wraps as the same memory (only
/// between cross-origin isolated realms, as a SharedArrayBuffer). It never leaves the process: storing it fails.
/// </summary>
public sealed class ClonedWasmMemory(ManagedWebEngine.Wasm.IWasmMemory memory)
{
    public ManagedWebEngine.Wasm.IWasmMemory Memory { get; } = memory;
}

/// <summary>
/// One end of a message channel (a MessagePort, or the implicit port of a worker), kept by the host and opaque to the realm.
/// Every member is thread-safe.
/// </summary>
public interface IScriptMessagePort
{
    /// <summary>
    /// Sends a message to the entangled port: it is delivered as a task on that port's thread, in order, once the port is
    /// started (<see cref="IScriptHost.StartPort"/>); dropped if either end is closed.
    /// </summary>
    void PostMessage(StructuredData message);

    /// <summary>Closes this end: nothing is sent or delivered any more, also not on the entangled port.</summary>
    void Close();
}

/// <summary>A dedicated worker the host started: the page's end of its implicit message channel, and how to stop it.</summary>
public interface IScriptWorker
{
    /// <summary>The page's end: what it sends arrives in the worker's global scope, what the worker posts arrives here.</summary>
    IScriptMessagePort Port { get; }

    /// <summary>
    /// <c>worker.terminate()</c>: stops the worker at once, also a script that is running there (it is canceled through
    /// <see cref="ScriptRealmOptions.Cancellation"/>); no message or error arrives from it afterwards.
    /// </summary>
    void Terminate();
}

/// <summary>The options of <c>new Worker(url, options)</c>: a module worker (<c>type: 'module'</c>) and its name.</summary>
public sealed record ScriptWorkerOptions(bool Module, string Name);

/// <summary>
/// What makes a realm a dedicated worker's global scope (<see cref="ScriptRealmOptions.Worker"/>): the worker's end of its
/// implicit message channel and its name.
/// </summary>
public sealed record ScriptWorkerScope(IScriptMessagePort Port, string Name);
