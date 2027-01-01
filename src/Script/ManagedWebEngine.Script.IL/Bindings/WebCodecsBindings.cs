using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// WebCodecs of a realm with a document in a secure context (#1512, #1578): the JavaScript of <see cref="WebCodecsScript"/>,
/// the same Jint runs (VideoDecoder, VideoEncoder, AudioDecoder, AudioEncoder, EncodedVideoChunk, EncodedAudioChunk,
/// VideoFrame and AudioData), over the host's codecs (<see cref="IScriptHost.IsCodecSupported"/>,
/// <see cref="IScriptHost.CreateCodec"/>) and its canvas image sources (<see cref="IScriptHost.GetCanvasImageSource"/>).
/// This class gives the script its native operations; codecs cross as handles (empty objects), bytes as Uint8Arrays, the
/// outputs come back as tasks. The own engine has no canvas bindings yet, so the function the script returns for drawImage
/// stays unused. Engine thread only.
/// </summary>
internal sealed class WebCodecsBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;
    private readonly ConditionalWeakTable<JsObject, IScriptCodec> _codecs = new();

    public WebCodecsBindings(Realm realm, DomBindings dom, CanvasBindings canvas)
    {
        _realm = realm;
        _dom = dom;
        var host = realm.Host;
        var native = NewObject();
        Set(native, "supported", args => host.IsCodecSupported(Config(Str(args, 0), WebIdl.Arg(args, 1))));
        Set(native, "create", args =>
        {
            var onOutput = realm.CallbackOf(WebIdl.Arg(args, 2) as JsFunction ?? throw Operations.TypeError("Illegal invocation"));
            if (host.CreateCodec(Config(Str(args, 0), WebIdl.Arg(args, 1)), onOutput) is not { } codec)
            {
                return null!;
            }

            var handle = NewObject();
            _codecs.Add(handle, codec);
            return handle;
        });
        Set(native, "decode", args =>
        {
            Codec(args).Decode(new EncodedMediaChunk(Operations.ToBoolean(WebIdl.Arg(args, 1)), Long(args, 2), NullableLong(args, 3), Bytes(args, 4)));
            return Undefined.Value;
        });
        Set(native, "encodeVideo", args =>
        {
            int width = Int(args, 3), height = Int(args, 4);
            var pixels = WebCodecsScript.ToBgra(Str(args, 1), Bytes(args, 2), width, height, premultiply: true);
            Codec(args).Encode(new CodecVideoFrame(width, height, width * 4, pixels, Long(args, 5), NullableLong(args, 6)), Operations.ToBoolean(WebIdl.Arg(args, 7)));
            return Undefined.Value;
        });
        Set(native, "encodeAudio", args =>
        {
            var samples = MemoryMarshal.Cast<byte, float>(Bytes(args, 1)).ToArray();
            Codec(args).Encode(new CodecAudioData(Int(args, 2), Int(args, 3), Int(args, 4), samples, Long(args, 5)));
            return Undefined.Value;
        });
        Set(native, "flush", args =>
        {
            Codec(args).Flush(Int(args, 1));
            return Undefined.Value;
        });
        Set(native, "reset", args =>
        {
            Codec(args).Reset();
            return Undefined.Value;
        });
        Set(native, "close", args =>
        {
            Codec(args).Close();
            return Undefined.Value;
        });
        Set(native, "take", args => Codec(args).TakeOutput() is { } output ? Output(output) : null!);
        Set(native, "fromImage", args =>
        {
            if (WebIdl.Arg(args, 0) is not HostObject { Target: Element element } wrapper || wrapper.Bindings != _dom
                || host.GetCanvasImageSource(element) is not { } bitmap)
            {
                return null!;
            }

            // The canvas's premultiplied BGRA, unpremultiplied as VideoFrame's BGRA.
            var result = NewObject();
            Field(result, "data", Uint8(WebCodecsScript.Unpremultiply(bitmap.Pixels.Span, bitmap.Width, bitmap.Height, bitmap.Stride)));
            Field(result, "width", (double)bitmap.Width);
            Field(result, "height", (double)bitmap.Height);
            return result;
        });
        Set(native, "toRgba", args =>
            _realm.TypedArrayOver(ElementKind.Uint8Clamped, WebCodecsScript.ToRgba(Str(args, 0), Bytes(args, 1), Int(args, 2), Int(args, 3))));
        // The install script returns the function drawImage asks for a VideoFrame's pixels (#1640, as in Jint).
        canvas.VideoFrameRgba = realm.RunBindingScript(WebCodecsScript.Source, WebCodecsScript.SourceUrl, [native]);
    }

    private IScriptCodec Codec(object[] args) =>
        WebIdl.Arg(args, 0) is JsObject handle && _codecs.TryGetValue(handle, out var codec) ? codec : throw Operations.TypeError("Illegal invocation");

    private JsObject Output(ScriptCodecOutput output)
    {
        var result = NewObject();
        if (output.Error is { } error)
        {
            Field(result, "error", error);
        }
        else if (output.Flushed is { } id)
        {
            Field(result, "flushed", (double)id);
        }
        else if (output.Frame is { } frame)
        {
            Field(result, "frame", Uint8(WebCodecsScript.Pack(frame.Pixels.Span, frame.Width, frame.Height, frame.Stride)));
            Field(result, "width", (double)frame.Width);
            Field(result, "height", (double)frame.Height);
            Field(result, "timestamp", (double)frame.Timestamp);
            Field(result, "duration", frame.Duration is { } d ? (double)d : null!);
        }
        else if (output.Audio is { } audio)
        {
            Field(result, "audio", Uint8(MemoryMarshal.AsBytes(audio.Samples.Span).ToArray()));
            Field(result, "sampleRate", (double)audio.SampleRate);
            Field(result, "channels", (double)audio.Channels);
            Field(result, "frames", (double)audio.Frames);
            Field(result, "timestamp", (double)audio.Timestamp);
        }
        else if (output.Chunk is { } chunk)
        {
            Field(result, "chunk", Uint8(chunk.Data.ToArray()));
            Field(result, "key", chunk.Key);
            Field(result, "timestamp", (double)chunk.Timestamp);
            Field(result, "duration", chunk.Duration is { } d ? (double)d : null!);
            if (!output.Description.IsEmpty)
            {
                Field(result, "description", Uint8(output.Description.ToArray()));
            }
        }

        return result;
    }

    /// <summary>The host's record of a configuration the script already checked (checkConfig), as Jint's.</summary>
    private static MediaCodecConfig Config(string iface, object config)
    {
        var kind = iface switch
        {
            "VideoDecoder" => MediaCodecKind.VideoDecoder,
            "VideoEncoder" => MediaCodecKind.VideoEncoder,
            "AudioDecoder" => MediaCodecKind.AudioDecoder,
            _ => MediaCodecKind.AudioEncoder,
        };
        object Get(string name) => Operations.Get(config, name);
        int Int(string name) => Get(name) is not Undefined and var v ? (int)Operations.ToUint32(Operations.ToNumber(v)) : 0;
        var avc = Get("avc");
        return new MediaCodecConfig(kind, Operations.ToString(Get("codec")))
        {
            Width = kind == MediaCodecKind.VideoDecoder ? Int("codedWidth") : Int("width"),
            Height = kind == MediaCodecKind.VideoDecoder ? Int("codedHeight") : Int("height"),
            SampleRate = Int("sampleRate"),
            Channels = Int("numberOfChannels"),
            Bitrate = Get("bitrate") is not Undefined and var bitrate ? (long)Operations.ToNumber(bitrate) : 0,
            Framerate = Get("framerate") is not Undefined and var rate ? Operations.ToNumber(rate) : 0,
            Description = Get("description") is not Undefined and var d ? ToBytes(d) : ReadOnlyMemory<byte>.Empty,
            AnnexB = avc is JsObject && Operations.ToString(Operations.Get(avc, "format")) == "annexb",
        };
    }

    /// <summary>The bytes a Uint8Array (or another view or buffer) shows, copied.</summary>
    private static byte[] ToBytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => throw Operations.TypeError("The argument is not a BufferSource."),
    };

    private static byte[] Bytes(object[] args, int index) => ToBytes(WebIdl.Arg(args, index));

    private JsTypedArray Uint8(byte[] bytes) => _realm.TypedArrayOver(ElementKind.Uint8, bytes);

    private static string Str(object[] args, int index) => Operations.ToString(WebIdl.Arg(args, index));

    private static int Int(object[] args, int index) => (int)Operations.ToNumber(WebIdl.Arg(args, index));

    private static long Long(object[] args, int index) => (long)Operations.ToNumber(WebIdl.Arg(args, index));

    private static long? NullableLong(object[] args, int index) =>
        WebIdl.Arg(args, index) is null or Undefined ? null : (long)Operations.ToNumber(WebIdl.Arg(args, index));

    private static void Field(JsObject target, string name, object value) => target.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));

    private JsObject NewObject() => new(_realm.ObjectPrototype);

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));
}
