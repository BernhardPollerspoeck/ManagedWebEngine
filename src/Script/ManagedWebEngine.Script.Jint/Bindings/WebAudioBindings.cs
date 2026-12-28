using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Web Audio of a realm with a document (#1510): BaseAudioContext, AudioContext, OfflineAudioContext, AudioBuffer,
/// AudioParam, AudioListener, PeriodicWave and the standard nodes, written in the engine-neutral JavaScript of <see cref="WebAudioScript"/> over native
/// functions on the graph the host keeps (<see cref="IScriptHost.CreateAudioContext"/>, <see cref="IAudioGraph"/>). The
/// rendering is the host's; the graph objects are handles here, never exposed to the page.
/// </summary>
internal sealed class WebAudioBindings
{
    /// <summary>The script URL of Web Audio's JavaScript; never a page position.</summary>
    public const string SourceUrl = WebAudioScript.SourceUrl;

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly JintRealm _realm;

    public WebAudioBindings(Engine engine, IScriptHost host, JintRealm realm)
    {
        _engine = engine;
        _host = host;
        _realm = realm;
        var native = new JsObject(engine);
        void Fn(string name, Func<JsValue[], JsValue> body) =>
            native.Set(name, new ClrFunction(engine, name, (_, args) => Guard(() => body(Padded(args)))));

        Fn("context", a =>
        {
            float? rate = a[0].IsUndefined() ? null : F(a[0]);
            var context = _host.CreateAudioContext(rate, Callback(a[1]), Callback(a[2]));
            return context is null ? JsValue.Null : Handle(context);
        });
        Fn("offline", a => _host.CreateOfflineAudioGraph(I(a[0]), F(a[1]), Callback(a[2])) is { } graph ? Handle(graph) : JsValue.Null);
        Fn("graphOf", a => Handle(Get<IScriptAudioContext>(a[0]).Graph));
        Fn("state", a => Get<IScriptAudioContext>(a[0]).State);
        Fn("latency", a => TypeConverter.ToString(a[1]) == "base" ? Get<IScriptAudioContext>(a[0]).BaseLatency : Get<IScriptAudioContext>(a[0]).OutputLatency);
        Fn("change", a =>
        {
            var context = Get<IScriptAudioContext>(a[0]);
            var done = Callback(a[2]);
            _ = TypeConverter.ToString(a[1]) switch
            {
                "resume" => context.Resume(done),
                "suspend" => context.Suspend(done),
                _ => context.Close(done),
            };
            return JsValue.Undefined;
        });
        Fn("time", a => Get<IScriptAudioContext>(a[0]).CurrentTime);
        Fn("offlineTime", a => Get<IAudioGraph>(a[0]).CurrentTime);
        Fn("rate", a => Get<IAudioGraph>(a[0]).SampleRate);
        Fn("render", a =>
        {
            Task<float[][]>? task = null;
            var done = a[2];
            var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
            {
                _engine.Call(done, task!.IsCompletedSuccessfully ? Channels(task.Result) : JsValue.Null);
                JintRealm.RunPromiseJobs(_engine);
                return JsValue.Undefined;
            }), [], null);
            task = _host.RenderOfflineAudio(Get<IAudioGraph>(a[0]), I(a[1]), completion);
            return task is not null;
        });
        Fn("decode", a =>
        {
            Task<AudioBufferData?>? task = null;
            var done = a[2];
            var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
            {
                var result = task!.IsCompletedSuccessfully ? task.Result : null;
                _engine.Call(done, result is null ? JsValue.Null : Channels(result.Channels));
                JintRealm.RunPromiseJobs(_engine);
                return JsValue.Undefined;
            }), [], null);
            task = _host.DecodeAudioData(a[0].AsUint8Array(), F(a[1]), completion);
            return task is not null;
        });
        // AudioWorklet (#1511): the module goes into the context's worklet scope; a node makes its processor there.
        Fn("addModule", a =>
        {
            Task<string?>? task = null;
            var done = a[2];
            var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
            {
                var error = task!.IsCompletedSuccessfully ? task.Result : "The module could not be loaded.";
                _engine.Call(done, error is null ? JsValue.Null : error);
                JintRealm.RunPromiseJobs(_engine);
                return JsValue.Undefined;
            }), [], null);
            task = _host.AddAudioWorkletModule(Get<IAudioGraph>(a[0]), TypeConverter.ToString(a[1]), completion);
            return task is not null;
        });
        Fn("workletProcessor", a => _host.AudioWorkletProcessor(Get<IAudioGraph>(a[0]), TypeConverter.ToString(a[1])) is { } parameters
            ? new JsArray(_engine, [.. parameters.Select(p => (JsValue)p.Name)])
            : JsValue.Null);
        Fn("workletNode", a =>
        {
            var transfer = a[6] is JsArray list ? list.ToArray() : [];
            StructuredData data;
            try
            {
                data = _realm.SerializeValue(a[5], transfer);
                _realm.DetachPorts(transfer);
            }
            catch (DomException exception)
            {
                throw new JavaScriptException(_engine.Construct(_engine.Global.Get("DOMException"), exception.Message, exception.Name));
            }

            var graph = Get<IAudioGraph>(a[0]);
            var name = TypeConverter.ToString(a[1]);
            var options = new AudioNodeOptions
            {
                NumberOfInputs = I(a[2]),
                NumberOfOutputs = I(a[3]),
                OutputChannelCount = [.. a[4].AsArray().Select(I)],
                Parameters = _host.AudioWorkletProcessor(graph, name) ?? [],
            };
            var onError = a[7];
            var node = _host.CreateAudioWorkletNode(graph, name, options, data, new JintRealm.JintCallback(onError, [], null));
            return node is null ? JsValue.Null : Handle(node);
        });
        Fn("trackSource", a => _host.CreateAudioTrackSource(Get<IAudioGraph>(a[0]), TypeConverter.ToString(a[1])) is { } source ? Handle(source) : JsValue.Null);
        Fn("elementSource", a => a[1] is NodeWrapper { Node: Element element } && _host.CreateMediaElementSource(Get<IAudioGraph>(a[0]), element) is { } source
            ? Handle(source) : JsValue.Null);
        Fn("streamDestination", a =>
        {
            if (_realm.MediaStreamOf is not { } stream
                || _host.CreateAudioStreamDestination(Get<IAudioGraph>(a[0]), I(a[1]), out var track) is not { } node || track is null)
            {
                return JsValue.Null;
            }

            return new JsArray(_engine, [Handle(node), _engine.Call(stream, track)]);
        });
        Fn("destination", a => Handle(Get<IAudioGraph>(a[0]).Destination));
        Fn("listener", a => Handle(Get<IAudioGraph>(a[0]).ListenerParam(TypeConverter.ToString(a[1]))));
        Fn("node", a =>
        {
            var options = new AudioNodeOptions
            {
                Channels = a[2].IsUndefined() ? 6 : I(a[2]),
                MaxDelayTime = a[3].IsUndefined() ? 1 : TypeConverter.ToNumber(a[3]),
                Feedforward = a[4].IsUndefined() ? [] : [.. a[4].AsArray().Select(v => TypeConverter.ToNumber(v))],
                Feedback = a[5].IsUndefined() ? [] : [.. a[5].AsArray().Select(v => TypeConverter.ToNumber(v))],
            };
            return Handle(Get<IAudioGraph>(a[0]).CreateNode(Enum.Parse<AudioNodeKind>(TypeConverter.ToString(a[1])), options));
        });
        Fn("info", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            return _engine.Intrinsics.Array.Construct([node.Id, node.NumberOfInputs, node.Kind == AudioNodeKind.Destination ? 0 : node.NumberOfOutputs]);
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

            return JsValue.Undefined;
        });
        Fn("disconnect", a => Get<IAudioNode>(a[0]).Disconnect(a[1].IsNull() ? null : Unwrap(a[1]), I(a[2]), I(a[3])));
        Fn("release", a =>
        {
            Get<IAudioNode>(a[0]).Release();
            return JsValue.Undefined;
        });
        Fn("getN", a => Get<IAudioNode>(a[0]).GetNumber(TypeConverter.ToString(a[1])));
        Fn("setN", a =>
        {
            Get<IAudioNode>(a[0]).SetNumber(TypeConverter.ToString(a[1]), TypeConverter.ToNumber(a[2]));
            return JsValue.Undefined;
        });
        Fn("getT", a => Get<IAudioNode>(a[0]).GetText(TypeConverter.ToString(a[1])));
        Fn("setT", a =>
        {
            Get<IAudioNode>(a[0]).SetText(TypeConverter.ToString(a[1]), TypeConverter.ToString(a[2]));
            return JsValue.Undefined;
        });
        Fn("channel", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            var name = TypeConverter.ToString(a[1]);
            if (!a[2].IsUndefined())
            {
                switch (name)
                {
                    case "channelCount":
                        var count = TypeConverter.ToNumber(a[2]);
                        node.ChannelCount = count is >= 0 and <= int.MaxValue ? (int)count : 0;
                        break;
                    case "channelCountMode":
                        node.ChannelCountMode = TypeConverter.ToString(a[2]) switch { "max" => ChannelCountMode.Max, "clamped-max" => ChannelCountMode.ClampedMax, _ => ChannelCountMode.Explicit };
                        break;
                    default:
                        node.ChannelInterpretation = TypeConverter.ToString(a[2]) == "discrete" ? ChannelInterpretation.Discrete : ChannelInterpretation.Speakers;
                        break;
                }

                return JsValue.Undefined;
            }

            return name switch
            {
                "channelCount" => node.ChannelCount,
                "channelCountMode" => node.ChannelCountMode switch { ChannelCountMode.Max => "max", ChannelCountMode.ClampedMax => "clamped-max", _ => "explicit" },
                _ => node.ChannelInterpretation == ChannelInterpretation.Discrete ? "discrete" : "speakers",
            };
        });
        Fn("param", a => Get<IAudioNode>(a[0]).Param(TypeConverter.ToString(a[1])) is { } param ? Handle(param) : JsValue.Null);
        Fn("p", a =>
        {
            var param = Get<IAudioParam>(a[0]);
            switch (TypeConverter.ToString(a[1]))
            {
                case "value":
                    return param.Value;
                case "setValue":
                    param.Value = F(a[2]);
                    break;
                case "info":
                    return _engine.Intrinsics.Array.Construct([param.DefaultValue, param.MinValue, param.MaxValue]);
                case "rate":
                    return param.IsARate ? "a-rate" : "k-rate";
                case "setRate":
                    param.IsARate = TypeConverter.ToString(a[2]) == "a-rate";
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
                    param.SetValueCurveAtTime(a[2].AsFloat32Array(), D(a[3]), D(a[4]));
                    break;
                case "cancelScheduledValues":
                    param.CancelScheduledValues(D(a[2]));
                    break;
                case "cancelAndHoldAtTime":
                    param.CancelAndHoldAtTime(D(a[2]));
                    break;
            }

            return JsValue.Undefined;
        });
        Fn("buffer", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            node.SetBuffer(a[1].IsNull() ? null : new AudioBufferData(F(a[2]), [.. a[1].AsArray().Select(c => c.AsFloat32Array())]));
            return JsValue.Undefined;
        });
        Fn("curve", a =>
        {
            Get<IAudioNode>(a[0]).SetCurve(a[1].IsNull() ? null : a[1].AsFloat32Array());
            return JsValue.Undefined;
        });
        Fn("wave", a =>
        {
            Get<IAudioNode>(a[0]).SetPeriodicWave(a[1].AsFloat32Array(), a[2].AsFloat32Array(), TypeConverter.ToBoolean(a[3]));
            return JsValue.Undefined;
        });
        Fn("start", a =>
        {
            Get<IAudioNode>(a[0]).Start(D(a[1]), D(a[2]), a[3].IsUndefined() ? double.PositiveInfinity : D(a[3]));
            return JsValue.Undefined;
        });
        Fn("stop", a =>
        {
            Get<IAudioNode>(a[0]).Stop(D(a[1]));
            return JsValue.Undefined;
        });
        Fn("response", a =>
        {
            var frequencies = a[1].AsFloat32Array();
            var magnitude = new float[frequencies.Length];
            var phase = new float[frequencies.Length];
            Get<IAudioNode>(a[0]).GetFrequencyResponse(frequencies, magnitude, phase);
            return _engine.Intrinsics.Array.Construct([_engine.Intrinsics.Float32Array.Construct(magnitude), _engine.Intrinsics.Float32Array.Construct(phase)]);
        });
        Fn("analyse", a =>
        {
            var node = Get<IAudioNode>(a[0]);
            var length = I(a[2]);
            switch (TypeConverter.ToString(a[1]))
            {
                case "floatFrequency":
                    var ff = new float[length];
                    node.GetFloatFrequencyData(ff);
                    return _engine.Intrinsics.Float32Array.Construct(ff);
                case "floatTime":
                    var ft = new float[length];
                    node.GetFloatTimeDomainData(ft);
                    return _engine.Intrinsics.Float32Array.Construct(ft);
                case "byteFrequency":
                    var bf = new byte[length];
                    node.GetByteFrequencyData(bf);
                    return _engine.Intrinsics.Uint8Array.Construct(bf);
                default:
                    var bt = new byte[length];
                    node.GetByteTimeDomainData(bt);
                    return _engine.Intrinsics.Uint8Array.Construct(bt);
            }
        });
        engine.Call(engine.Evaluate(Prepared), native);
    }

    private JsValue Guard(Func<JsValue> body)
    {
        try
        {
            return body();
        }
        catch (WebAudioException exception)
        {
            throw exception.Name switch
            {
                "RangeError" => new JavaScriptException(_engine.Construct(_engine.Global.Get("RangeError"), exception.Message)),
                "TypeError" => new JavaScriptException(_engine.Intrinsics.TypeError, exception.Message),
                _ => new JavaScriptException(_engine.Construct(_engine.Global.Get("DOMException"), exception.Message, exception.Name)),
            };
        }
        catch (NotSupportedException)
        {
            throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");
        }
    }

    // The native functions read their arguments by position; the shim leaves trailing ones out.
    private static JsValue[] Padded(JsValue[] args)
    {
        if (args.Length >= 8)
        {
            return args;
        }

        var padded = new JsValue[8];
        args.CopyTo(padded, 0);
        for (var i = args.Length; i < padded.Length; i++)
        {
            padded[i] = JsValue.Undefined;
        }

        return padded;
    }

    // A graph object as an opaque script object the shim keeps in its internal state: it lives as long as the wrapper that
    // holds it, so a node, parameter or graph the page dropped is collected with it.
    private HandleObject Handle(object value) => new(_engine, value);

    private object? Unwrap(JsValue handle) => (handle as HandleObject)?.Value;

    private T Get<T>(JsValue handle) => Unwrap(handle) is T value ? value : throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");

    private sealed class HandleObject(Engine engine, object value) : ObjectInstance(engine)
    {
        public object Value { get; } = value;
    }

    private JsValue Channels(float[][] channels) =>
        _engine.Intrinsics.Array.Construct([.. channels.Select(c => (JsValue)_engine.Intrinsics.Float32Array.Construct(c))]);

    private static JintRealm.JintCallback Callback(JsValue function) => new(function, [], null);

    private static int I(JsValue value) => TypeConverter.ToInt32(value);

    private static float F(JsValue value) => (float)TypeConverter.ToNumber(value);

    private static double D(JsValue value) => TypeConverter.ToNumber(value);

    // Parsed once per process: every document's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = WebAudioScript.Source;
}
