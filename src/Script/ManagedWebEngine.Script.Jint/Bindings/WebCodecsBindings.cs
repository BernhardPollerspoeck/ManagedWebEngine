using System.Runtime.InteropServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// WebCodecs (#1512) of a realm with a document: VideoDecoder, VideoEncoder, AudioDecoder and AudioEncoder with
/// <c>isConfigSupported</c>, EncodedVideoChunk, EncodedAudioChunk, VideoFrame and AudioData, written in JavaScript
/// (<see cref="WebCodecsScript"/>, shared with the own engine Script.IL, #1578) on the host's codecs (<see cref="IScriptHost.IsCodecSupported"/>, <see cref="IScriptHost.CreateCodec"/>).
/// The codec's state machine (configure, decode or encode, flush, reset, close, the queue sizes and the dequeue event) follows
/// the WebCodecs specification; the work runs in the backend, its outputs come back as tasks. Pixels cross as Uint8Arrays:
/// a decoded frame is BGRX, a frame from a buffer keeps its format (I420, RGBA, RGBX, BGRA, BGRX), a frame of a canvas or an
/// image or a video is BGRA. A VideoFrame can be drawn with <c>drawImage</c> (the canvas bindings call the function the
/// install script returns, <see cref="CanvasBindings.VideoFrameRgba"/>) and made from a canvas, an image or a video.
/// Only in a secure context, as WebCodecs' interfaces are <c>[SecureContext]</c>.
/// </summary>
internal sealed class WebCodecsBindings
{
    /// <summary>The script URL of the WebCodecs interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = WebCodecsScript.SourceUrl;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(WebCodecsScript.Source, SourceUrl);

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptCodec> _codecs = new();

    public WebCodecsBindings(Engine engine, IScriptHost host, CanvasBindings canvas)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        Set(native, "supported", args => _host.IsCodecSupported(Config(TypeConverter.ToString(args[0]), args[1])));
        Set(native, "create", args =>
        {
            var codec = _host.CreateCodec(Config(TypeConverter.ToString(args[0]), args[1]), new JintRealm.JintCallback(args[2], [], null));
            if (codec is null)
            {
                return JsValue.Null;
            }

            var handle = new JsObject(_engine);
            _codecs.Add(handle, codec);
            return handle;
        });
        Set(native, "decode", args =>
        {
            Codec(args[0]).Decode(new EncodedMediaChunk(TypeConverter.ToBoolean(args[1]), Long(args[2]), NullableLong(args[3]), args[4].AsUint8Array()));
            return JsValue.Undefined;
        });
        Set(native, "encodeVideo", args =>
        {
            int width = I(args[3]), height = I(args[4]);
            var pixels = WebCodecsScript.ToBgra(TypeConverter.ToString(args[1]), args[2].AsUint8Array(), width, height, premultiply: true);
            Codec(args[0]).Encode(new CodecVideoFrame(width, height, width * 4, pixels, Long(args[5]), NullableLong(args[6])), TypeConverter.ToBoolean(args[7]));
            return JsValue.Undefined;
        });
        Set(native, "encodeAudio", args =>
        {
            var samples = MemoryMarshal.Cast<byte, float>(args[1].AsUint8Array()).ToArray();
            Codec(args[0]).Encode(new CodecAudioData(I(args[2]), I(args[3]), I(args[4]), samples, Long(args[5])));
            return JsValue.Undefined;
        });
        Set(native, "flush", args =>
        {
            Codec(args[0]).Flush(I(args[1]));
            return JsValue.Undefined;
        });
        Set(native, "reset", args =>
        {
            Codec(args[0]).Reset();
            return JsValue.Undefined;
        });
        Set(native, "close", args =>
        {
            Codec(args[0]).Close();
            return JsValue.Undefined;
        });
        Set(native, "take", args => Codec(args[0]).TakeOutput() is { } output ? Output(output) : JsValue.Null);
        Set(native, "fromImage", args =>
        {
            if (args[0] is not NodeWrapper { Node: Element element } || _host.GetCanvasImageSource(element) is not { } bitmap)
            {
                return JsValue.Null;
            }

            // The canvas's premultiplied BGRA, unpremultiplied as VideoFrame's BGRA.
            var pixels = WebCodecsScript.Unpremultiply(bitmap.Pixels.Span, bitmap.Width, bitmap.Height, bitmap.Stride);

            var result = new JsObject(_engine);
            result.Set("data", _engine.Intrinsics.Uint8Array.Construct(pixels));
            result.Set("width", bitmap.Width);
            result.Set("height", bitmap.Height);
            return result;
        });
        Set(native, "toRgba", args =>
        {
            int width = I(args[2]), height = I(args[3]);
            return _engine.Intrinsics.Uint8ClampedArray.Construct(WebCodecsScript.ToRgba(TypeConverter.ToString(args[0]), args[1].AsUint8Array(), width, height));
        });
        Set(native, "convert", args =>
        {
            int width = I(args[3]), height = I(args[4]);
            return _engine.Intrinsics.Uint8Array.Construct(
                WebCodecsScript.Convert(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1]), args[2].AsUint8Array(), width, height));
        });
        var install = engine.Evaluate(Prepared);
        canvas.VideoFrameRgba = engine.Call(install, native);
    }

    private void Set(JsObject native, string name, Func<JsValue[], JsValue> body) =>
        native.Set(name, new ClrFunction(_engine, name, (_, args) => body(args)));

    private IScriptCodec Codec(JsValue handle) =>
        handle is ObjectInstance o && _codecs.TryGetValue(o, out var codec) ? codec : throw new JavaScriptException("Illegal invocation");

    private JsValue Output(ScriptCodecOutput output)
    {
        var result = new JsObject(_engine);
        if (output.Error is { } error)
        {
            result.Set("error", error);
        }
        else if (output.Flushed is { } id)
        {
            result.Set("flushed", id);
        }
        else if (output.Frame is { } frame)
        {
            // Packed BGRX rows: VideoFrame's layout has no padding.
            var pixels = WebCodecsScript.Pack(frame.Pixels.Span, frame.Width, frame.Height, frame.Stride);
            result.Set("frame", _engine.Intrinsics.Uint8Array.Construct(pixels));
            result.Set("width", frame.Width);
            result.Set("height", frame.Height);
            result.Set("timestamp", frame.Timestamp);
            result.Set("duration", frame.Duration is { } d ? d : JsValue.Null);
        }
        else if (output.Audio is { } audio)
        {
            result.Set("audio", _engine.Intrinsics.Uint8Array.Construct(MemoryMarshal.AsBytes(audio.Samples.Span).ToArray()));
            result.Set("sampleRate", audio.SampleRate);
            result.Set("channels", audio.Channels);
            result.Set("frames", audio.Frames);
            result.Set("timestamp", audio.Timestamp);
        }
        else if (output.Chunk is { } chunk)
        {
            result.Set("chunk", _engine.Intrinsics.Uint8Array.Construct(chunk.Data.ToArray()));
            result.Set("key", chunk.Key);
            result.Set("timestamp", chunk.Timestamp);
            result.Set("duration", chunk.Duration is { } d ? d : JsValue.Null);
            if (!output.Description.IsEmpty)
            {
                result.Set("description", _engine.Intrinsics.Uint8Array.Construct(output.Description.ToArray()));
            }
        }

        return result;
    }

    /// <summary>The host's record of a configuration the script already checked (checkConfig).</summary>
    private static MediaCodecConfig Config(string iface, JsValue config)
    {
        var kind = iface switch
        {
            "VideoDecoder" => MediaCodecKind.VideoDecoder,
            "VideoEncoder" => MediaCodecKind.VideoEncoder,
            "AudioDecoder" => MediaCodecKind.AudioDecoder,
            _ => MediaCodecKind.AudioEncoder,
        };
        var o = config.AsObject();
        int Int(string name) => o.Get(name) is { } v && !v.IsUndefined() ? (int)TypeConverter.ToUint32(v) : 0;
        var avc = o.Get("avc");
        return new MediaCodecConfig(kind, TypeConverter.ToString(o.Get("codec")))
        {
            Width = kind == MediaCodecKind.VideoDecoder ? Int("codedWidth") : Int("width"),
            Height = kind == MediaCodecKind.VideoDecoder ? Int("codedHeight") : Int("height"),
            SampleRate = Int("sampleRate"),
            Channels = Int("numberOfChannels"),
            Bitrate = o.Get("bitrate") is { } bitrate && !bitrate.IsUndefined() ? (long)TypeConverter.ToNumber(bitrate) : 0,
            Framerate = o.Get("framerate") is { } rate && !rate.IsUndefined() ? TypeConverter.ToNumber(rate) : 0,
            Description = o.Get("description") is { } d && !d.IsUndefined() ? d.AsUint8Array() : ReadOnlyMemory<byte>.Empty,
            AnnexB = avc.IsObject() && TypeConverter.ToString(avc.AsObject().Get("format")) == "annexb",
        };
    }

    private static int I(JsValue value) => (int)TypeConverter.ToNumber(value);

    private static long Long(JsValue value) => (long)TypeConverter.ToNumber(value);

    private static long? NullableLong(JsValue value) => value.IsNull() || value.IsUndefined() ? null : (long)TypeConverter.ToNumber(value);
}
