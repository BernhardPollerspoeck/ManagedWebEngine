using System.Runtime.InteropServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Web Audio of a realm with a document (#1510, #1579): the JavaScript of <see cref="WebAudioScript"/>, the same Jint runs
/// (BaseAudioContext, AudioContext, OfflineAudioContext, AudioBuffer, AudioParam, AudioListener, PeriodicWave and the standard
/// nodes), over native functions on the graph the host keeps (<see cref="IScriptHost.CreateAudioContext"/>,
/// <see cref="IAudioGraph"/>), with AudioWorklet and the MediaStream and media element sources and the MediaStream
/// destination of #1511 (<see cref="IScriptHost.AddAudioWorkletModule"/>, <see cref="IScriptHost.CreateAudioWorkletNode"/>,
/// <see cref="IScriptHost.CreateAudioTrackSource"/>, <see cref="IScriptHost.CreateMediaElementSource"/>,
/// <see cref="IScriptHost.CreateAudioStreamDestination"/>). The rendering is the host's; the graph objects are opaque handles here, never exposed to the
/// page. Engine thread only.
/// </summary>
internal sealed class WebAudioBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;

    /// <param name="streamOf">The Media Capture script's function that makes a MediaStream of a track's JSON (MediaCaptureBindings.StreamOf).</param>
    public WebAudioBindings(Realm realm, DomBindings dom, JsFunction streamOf)
    {
        _realm = realm;
        _dom = dom;
        var host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        void Fn(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => Guard(() => body(Padded(args)))), PropertyFlags.All));

        Fn("context", a =>
        {
            float? rate = a[0] is Undefined ? null : F(a[0]);
            var context = host.CreateAudioContext(rate, Callback(a[1]), Callback(a[2]));
            return context is null ? null! : Handle(context);
        });
        Fn("offline", a => host.CreateOfflineAudioGraph(I(a[0]), F(a[1]), Callback(a[2])) is { } graph ? Handle(graph) : null!);
        Fn("graphOf", a => Handle(Get<IScriptAudioContext>(a[0]).Graph));
        Fn("state", a => Get<IScriptAudioContext>(a[0]).State);
        Fn("latency", a => Operations.ToString(a[1]) == "base" ? Get<IScriptAudioContext>(a[0]).BaseLatency : Get<IScriptAudioContext>(a[0]).OutputLatency);
        Fn("change", a =>
        {
            var context = Get<IScriptAudioContext>(a[0]);
            var done = Callback(a[2]);
            _ = Operations.ToString(a[1]) switch
            {
                "resume" => context.Resume(done),
                "suspend" => context.Suspend(done),
                _ => context.Close(done),
            };
            return Undefined.Value;
        });
        Fn("time", a => Get<IScriptAudioContext>(a[0]).CurrentTime);
        Fn("offlineTime", a => Get<IAudioGraph>(a[0]).CurrentTime);
        Fn("rate", a => (double)Get<IAudioGraph>(a[0]).SampleRate);
        Fn("render", a =>
        {
            Task<float[][]>? task = null;
            var done = a[2];
            var completion = realm.CallbackOf(_ =>
                Operations.Call(done, Undefined.Value, [task!.IsCompletedSuccessfully ? Channels(task.Result) : null!], "complete"));
            task = host.RenderOfflineAudio(Get<IAudioGraph>(a[0]), I(a[1]), completion);
            return task is not null;
        });
        Fn("decode", a =>
        {
            Task<AudioBufferData?>? task = null;
            var done = a[2];
            var completion = realm.CallbackOf(_ =>
            {
                var result = task!.IsCompletedSuccessfully ? task.Result : null;
                return Operations.Call(done, Undefined.Value, [result is null ? null! : Channels(result.Channels)], "complete");
            });
            task = host.DecodeAudioData(Bytes(a[0]), F(a[1]), completion);
            return task is not null;
        });
        // AudioWorklet (#1511): the module goes into the context's worklet scope; a node makes its processor there.
        Fn("addModule", a =>
        {
            Task<string?>? task = null;
            var done = a[2];
            var completion = realm.CallbackOf(_ =>
            {
                var error = task!.IsCompletedSuccessfully ? task.Result : "The module could not be loaded.";
                return Operations.Call(done, Undefined.Value, [error is null ? null! : error], "complete");
            });
            task = host.AddAudioWorkletModule(Get<IAudioGraph>(a[0]), Operations.ToString(a[1]), completion);
            return task is not null;
        });
        Fn("workletProcessor", a => host.AudioWorkletProcessor(Get<IAudioGraph>(a[0]), Operations.ToString(a[1])) is { } parameters
            ? Runtime.CreateArray([.. parameters.Select(p => (object)p.Name)])
            : null!);
        Fn("workletNode", a =>
        {
            // The processor's options and its end of the node's port, as a structured clone with the port transferred.
            var transfer = a[6] is JsArray ? WebIdl.Sequence(a[6], value => value, "AudioWorkletNode") : [];
            var data = realm.SerializeWithTransfer(a[5], transfer);
            // The port went to the worklet's realm: detached here, as a port posted with postMessage (and as in Jint).
            foreach (var port in transfer.OfType<JsObject>())
            {
                realm.Messaging?.Detach(port);
            }
            var graph = Get<IAudioGraph>(a[0]);
            var name = Operations.ToString(a[1]);
            var options = new AudioNodeOptions
            {
                NumberOfInputs = I(a[2]),
                NumberOfOutputs = I(a[3]),
                OutputChannelCount = [.. WebIdl.Sequence(a[4], I, "AudioWorkletNode")],
                Parameters = host.AudioWorkletProcessor(graph, name) ?? [],
            };
            var node = host.CreateAudioWorkletNode(graph, name, options, data, Callback(a[7]));
            return node is null ? null! : Handle(node);
        });
        Fn("trackSource", a => host.CreateAudioTrackSource(Get<IAudioGraph>(a[0]), Operations.ToString(a[1])) is { } source ? Handle(source) : null!);
        Fn("elementSource", a => a[1] is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom
            && host.CreateMediaElementSource(Get<IAudioGraph>(a[0]), element) is { } source
            ? Handle(source)
            : null!);
        Fn("streamDestination", a =>
        {
            if (host.CreateAudioStreamDestination(Get<IAudioGraph>(a[0]), I(a[1]), out var track) is not { } node || track is null)
            {
                return null!;
            }

            return Runtime.CreateArray([Handle(node), streamOf.Call(Undefined.Value, [track])]);
        });
        Fn("destination", a => Handle(Get<IAudioGraph>(a[0]).Destination));
        Fn("listener", a => Handle(Get<IAudioGraph>(a[0]).ListenerParam(Operations.ToString(a[1]))));
        Fn("node", a =>
        {
            var options = new AudioNodeOptions
            {
                Channels = a[2] is Undefined ? 6 : I(a[2]),
                MaxDelayTime = a[3] is Undefined ? 1 : Operations.ToNumber(a[3]),
                Feedforward = a[4] is Undefined ? [] : [.. Numbers(a[4])],
                Feedback = a[5] is Undefined ? [] : [.. Numbers(a[5])],
            };
            return Handle(Get<IAudioGraph>(a[0]).CreateNode(Enum.Parse<AudioNodeKind>(Operations.ToString(a[1])), options));
        });
        Fn("info", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            return Runtime.CreateArray([(double)node.Id, (double)node.NumberOfInputs, (double)(node.Kind == AudioNodeKind.Destination ? 0 : node.NumberOfOutputs)]);
        });
        Fn("connect", a =>
        {
            var source = Get<IAudioNode>(a[0]);
            switch (Unwrap(a[1]))
            {
                case IAudioNode node:
                    source.Connect(node, I(a[2]), I(a[3]));
                    break;
                case IAudioParam param:
                    source.Connect(param, I(a[2]));
                    break;
            }

            return Undefined.Value;
        });
        Fn("disconnect", a => Get<IAudioNode>(a[0]).Disconnect(a[1] is null ? null : Unwrap(a[1]), I(a[2]), I(a[3])));
        Fn("release", a =>
        {
            Get<IAudioNode>(a[0]).Release();
            return Undefined.Value;
        });
        Fn("getN", a => Get<IAudioNode>(a[0]).GetNumber(Operations.ToString(a[1])));
        Fn("setN", a =>
        {
            Get<IAudioNode>(a[0]).SetNumber(Operations.ToString(a[1]), Operations.ToNumber(a[2]));
            return Undefined.Value;
        });
        Fn("getT", a => Get<IAudioNode>(a[0]).GetText(Operations.ToString(a[1])));
        Fn("setT", a =>
        {
            Get<IAudioNode>(a[0]).SetText(Operations.ToString(a[1]), Operations.ToString(a[2]));
            return Undefined.Value;
        });
        Fn("channel", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            var name = Operations.ToString(a[1]);
            if (a[2] is not Undefined)
            {
                switch (name)
                {
                    case "channelCount":
                        var count = Operations.ToNumber(a[2]);
                        node.ChannelCount = count is >= 0 and <= int.MaxValue ? (int)count : 0;
                        break;
                    case "channelCountMode":
                        node.ChannelCountMode = Operations.ToString(a[2]) switch { "max" => ChannelCountMode.Max, "clamped-max" => ChannelCountMode.ClampedMax, _ => ChannelCountMode.Explicit };
                        break;
                    default:
                        node.ChannelInterpretation = Operations.ToString(a[2]) == "discrete" ? ChannelInterpretation.Discrete : ChannelInterpretation.Speakers;
                        break;
                }

                return Undefined.Value;
            }

            return name switch
            {
                "channelCount" => (double)node.ChannelCount,
                "channelCountMode" => node.ChannelCountMode switch { ChannelCountMode.Max => "max", ChannelCountMode.ClampedMax => "clamped-max", _ => "explicit" },
                _ => node.ChannelInterpretation == ChannelInterpretation.Discrete ? "discrete" : "speakers",
            };
        });
        Fn("param", a => Get<IAudioNode>(a[0]).Param(Operations.ToString(a[1])) is { } param ? Handle(param) : null!);
        Fn("p", a =>
        {
            var param = Get<IAudioParam>(a[0]);
            switch (Operations.ToString(a[1]))
            {
                case "value":
                    return (double)param.Value;
                case "setValue":
                    param.Value = F(a[2]);
                    break;
                case "info":
                    return Runtime.CreateArray([(double)param.DefaultValue, (double)param.MinValue, (double)param.MaxValue]);
                case "rate":
                    return param.IsARate ? "a-rate" : "k-rate";
                case "setRate":
                    param.IsARate = Operations.ToString(a[2]) == "a-rate";
                    break;
                case "setValueAtTime":
                    param.SetValueAtTime(F(a[2]), D(a[3]));
                    break;
                case "linearRampToValueAtTime":
                    param.LinearRampToValueAtTime(F(a[2]), D(a[3]));
                    break;
                case "exponentialRampToValueAtTime":
                    param.ExponentialRampToValueAtTime(F(a[2]), D(a[3]));
                    break;
                case "setTargetAtTime":
                    param.SetTargetAtTime(F(a[2]), D(a[3]), D(a[4]));
                    break;
                case "setValueCurveAtTime":
                    param.SetValueCurveAtTime(Floats(a[2]), D(a[3]), D(a[4]));
                    break;
                case "cancelScheduledValues":
                    param.CancelScheduledValues(D(a[2]));
                    break;
                case "cancelAndHoldAtTime":
                    param.CancelAndHoldAtTime(D(a[2]));
                    break;
            }

            return Undefined.Value;
        });
        Fn("buffer", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            node.SetBuffer(a[1] is null ? null : new AudioBufferData(F(a[2]), [.. WebIdl.Sequence(a[1], Floats, "AudioBuffer")]));
            return Undefined.Value;
        });
        Fn("curve", a =>
        {
            Get<IAudioNode>(a[0]).SetCurve(a[1] is null ? null : Floats(a[1]));
            return Undefined.Value;
        });
        Fn("wave", a =>
        {
            Get<IAudioNode>(a[0]).SetPeriodicWave(Floats(a[1]), Floats(a[2]), Operations.ToBoolean(a[3]));
            return Undefined.Value;
        });
        Fn("start", a =>
        {
            Get<IAudioNode>(a[0]).Start(D(a[1]), D(a[2]), a[3] is Undefined ? double.PositiveInfinity : D(a[3]));
            return Undefined.Value;
        });
        Fn("stop", a =>
        {
            Get<IAudioNode>(a[0]).Stop(D(a[1]));
            return Undefined.Value;
        });
        Fn("response", a =>
        {
            var frequencies = Floats(a[1]);
            var magnitude = new float[frequencies.Length];
            var phase = new float[frequencies.Length];
            Get<IAudioNode>(a[0]).GetFrequencyResponse(frequencies, magnitude, phase);
            return Runtime.CreateArray([Float32(magnitude), Float32(phase)]);
        });
        Fn("analyse", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            var length = I(a[2]);
            switch (Operations.ToString(a[1]))
            {
                case "floatFrequency":
                    var ff = new float[length];
                    node.GetFloatFrequencyData(ff);
                    return Float32(ff);
                case "floatTime":
                    var ft = new float[length];
                    node.GetFloatTimeDomainData(ft);
                    return Float32(ft);
                case "byteFrequency":
                    var bf = new byte[length];
                    node.GetByteFrequencyData(bf);
                    return _realm.NewTypedArray(ElementKind.Uint8, bf);
                default:
                    var bt = new byte[length];
                    node.GetByteTimeDomainData(bt);
                    return _realm.NewTypedArray(ElementKind.Uint8, bt);
            }
        });
        realm.RunBindingScript(WebAudioScript.Source, WebAudioScript.SourceUrl, [native]);
    }

    // The graph's errors as the realm's: RangeError, TypeError or a DOMException of the name; an operation a graph object
    // does not support is an illegal invocation (as Jint's).
    private object Guard(Func<object> body)
    {
        try
        {
            return body();
        }
        catch (WebAudioException exception)
        {
            throw exception.Name switch
            {
                "RangeError" or "TypeError" => new JsThrow(_realm.MakeError(exception.Name, exception.Message)),
                _ => _dom.DomError(exception.Name, exception.Message),
            };
        }
        catch (NotSupportedException)
        {
            throw Operations.TypeError("Illegal invocation");
        }
        catch (DomException exception)
        {
            // A DataCloneError of the processor options' structured clone.
            throw _dom.DomError(exception.Name, exception.Message);
        }
    }

    // The native functions read their arguments by position (workletNode's eight the most); the shim leaves trailing ones out.
    private static object[] Padded(object[] args)
    {
        if (args.Length >= 8)
        {
            return args;
        }

        var padded = new object[8];
        args.CopyTo(padded, 0);
        for (var i = args.Length; i < padded.Length; i++)
        {
            padded[i] = Undefined.Value;
        }

        return padded;
    }

    // A graph object as an opaque script object the shim keeps in its internal state: it lives as long as the wrapper that
    // holds it, so a node, parameter or graph the page dropped is collected with it.
    private static HandleObject Handle(object value) => new(value);

    private static object? Unwrap(object handle) => (handle as HandleObject)?.Value;

    private static T Get<T>(object handle) => Unwrap(handle) is T value ? value : throw Operations.TypeError("Illegal invocation");

    private sealed class HandleObject(object value) : JsObject(null)
    {
        public object Value { get; } = value;
    }

    private object Channels(float[][] channels) => Runtime.CreateArray([.. channels.Select(c => (object)Float32(c))]);

    private JsTypedArray Float32(float[] values) => _realm.NewTypedArray(ElementKind.Float32, MemoryMarshal.AsBytes(values.AsSpan()));

    // The floats a Float32Array shows, copied.
    private static float[] Floats(object value) => value is JsTypedArray { Kind: ElementKind.Float32 } view
        ? MemoryMarshal.Cast<byte, float>(view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * 4)).ToArray()
        : throw Operations.TypeError("The argument is not a Float32Array.");

    // The bytes a Uint8Array (or another view or buffer) shows, copied.
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => throw Operations.TypeError("The argument is not a BufferSource."),
    };

    private static IEnumerable<double> Numbers(object value) => WebIdl.Sequence(value, Operations.ToNumber, "AudioNode");

    private ScriptCallback Callback(object function) =>
        _realm.CallbackOf(function as JsFunction ?? throw Operations.TypeError("Illegal invocation"));

    private static int I(object value) => Operations.ToInt32(value);

    private static float F(object value) => (float)Operations.ToNumber(value);

    private static double D(object value) => Operations.ToNumber(value);
}
