using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Streams Standard in windows and workers (#1430): ReadableStream (default and byte streams, default and BYOB readers,
/// tee, pipeTo, pipeThrough, async iteration, ReadableStream.from), WritableStream with its writer, TransformStream, the
/// queuing strategies, CompressionStream and DecompressionStream, and the cross-realm transform that carries a transferred
/// stream over a MessagePort. The interfaces are written in JavaScript (<see cref="Source"/>) after the spec's abstract
/// operations, with the realm's promises as microtasks; this class gives them the compression on System.IO.Compression.
/// <see cref="Internals"/> is the object the network bindings (Request and Response bodies, TextEncoderStream,
/// TextDecoderStream) and the structured clone (transfer) use.
/// </summary>
internal sealed class StreamsBindings
{
    /// <summary>The script URL of the streams' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:streams-bindings";

    private readonly Engine _engine;

    public StreamsBindings(Engine engine)
    {
        _engine = engine;
        var native = new JsObject(engine);
        native.Set("compressor", new ClrFunction(engine, "compressor", (_, args) => Codec(StreamCodec.Compressor(TypeConverter.ToString(args[0])))));
        native.Set("decompressor", new ClrFunction(engine, "decompressor", (_, args) => Codec(StreamCodec.Decompressor(TypeConverter.ToString(args[0])))));
        var install = engine.Evaluate(Prepared);
        Internals = engine.Call(install, native);
    }

    /// <summary>The streams' internal operations for the other bindings: isReadable, isWritable, locked, disturbed, ….</summary>
    public JsValue Internals { get; }

    /// <summary>Gives the cross-realm transform the realm's MessageChannel; called once the messaging bindings are in.</summary>
    public void UseMessageChannel(JsValue messageChannel) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("useMessageChannel"), Internals, [messageChannel]);

    /// <summary>Whether <paramref name="candidate"/> is an object of the streams (a stream, reader, writer or controller).</summary>
    public bool IsStreamObject(JsValue candidate) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("isStreamObject"), Internals, [candidate]).AsBoolean();

    /// <summary>
    /// The kind ("readable", "writable" or "transform") of <paramref name="stream"/> when it is a stream that can be
    /// transferred, null when it is no stream; throws a DataCloneError when it is locked. Changes nothing.
    /// </summary>
    public string? TransferKind(JsValue stream)
    {
        var kind = _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("transferKind"), Internals, [stream]);
        return kind.IsString() ? kind.AsString() : null;
    }

    /// <summary>
    /// Transfers <paramref name="stream"/>, checked with <see cref="TransferKind"/>: pipes it through a new message channel
    /// and returns the channel's other end (a TransformStream: the ends for its readable and its writable side).
    /// </summary>
    public (JsValue Port, JsValue WritablePort) Transfer(JsValue stream)
    {
        var pair = (global::Jint.Native.Object.ObjectInstance)_engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("transfer"), Internals, [stream]);
        return (pair.Get("port"), pair.Get("writablePort"));
    }

    /// <summary>
    /// The stream that a transferred stream of <paramref name="kind"/> becomes in this realm, on its port (a TransformStream:
    /// its readable side on <paramref name="port"/>, its writable side on <paramref name="writablePort"/>).
    /// </summary>
    public JsValue Receive(string kind, JsValue port, JsValue writablePort) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("receive"), Internals, [kind, port, writablePort]);

    /// <summary>
    /// compressor(format) and decompressor(format): an object with write(bytes) and end(), each [the bytes produced so far,
    /// the TypeError's message or undefined] (<see cref="StreamCodec"/>).
    /// </summary>
    private JsValue Codec(StreamCodec.ICodec codec)
    {
        var result = new JsObject(_engine);
        result.Set("write", new ClrFunction(_engine, "write", (_, args) => Result(codec.Write(args[0].AsUint8Array()))));
        result.Set("end", new ClrFunction(_engine, "end", (_, _) => Result(codec.End())));
        return result;
    }

    private JsArray Result((byte[] Bytes, string? Error) step) =>
        new(_engine, [_engine.Intrinsics.ArrayBuffer.Construct(step.Bytes), step.Error is null ? JsValue.Undefined : new JsString(step.Error)]);

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = StreamsScript.Source;
}
