using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Web Audio of a realm with a document (#1510): BaseAudioContext, AudioContext, OfflineAudioContext, AudioBuffer,
/// AudioParam, AudioListener, PeriodicWave and the standard nodes, written in JavaScript (<see cref="Source"/>) over native
/// functions on the graph the host keeps (<see cref="IScriptHost.CreateAudioContext"/>, <see cref="IAudioGraph"/>). The
/// rendering is the host's; the graph objects are handles here, never exposed to the page.
/// </summary>
internal sealed class WebAudioBindings
{
    /// <summary>The script URL of Web Audio's JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:webaudio-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly List<object> _handles = [];

    public WebAudioBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        void Fn(string name, Func<JsValue[], JsValue> body) =>
            native.Set(name, new ClrFunction(engine, name, (_, args) => Guard(() => body(Padded(args)))));

        Fn("context", a =>
        {
            float? rate = a[0].IsUndefined() ? null : F(a[0]);
            var context = _host.CreateAudioContext(rate, Callback(a[1]), Callback(a[2]));
            return context is null ? -1 : Handle(context);
        });
        Fn("offline", a => _host.CreateOfflineAudioGraph(I(a[0]), F(a[1]), Callback(a[2])) is { } graph ? Handle(graph) : -1);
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
        Fn("time", a => Get<IAudioGraph>(a[0]) is var graph ? graph.RenderedFrames / (double)graph.SampleRate : 0);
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
        Fn("info", a => Get<IAudioNode>(a[0]) is var node
            ? _engine.Intrinsics.Array.Construct([node.Id, node.NumberOfInputs, node.Kind == AudioNodeKind.Destination ? 0 : node.NumberOfOutputs])
            : JsValue.Undefined);
        Fn("connect", a =>
        {
            var source = Get<IAudioNode>(a[0]);
            switch (_handles[I(a[1])])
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
        Fn("disconnect", a => Get<IAudioNode>(a[0]).Disconnect(I(a[1]) < 0 ? null : _handles[I(a[1])], I(a[2]), I(a[3])));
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
        Fn("param", a => Get<IAudioNode>(a[0]).Param(TypeConverter.ToString(a[1])) is { } param ? Handle(param) : -1);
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
        if (args.Length >= 6)
        {
            return args;
        }

        var padded = new JsValue[6];
        args.CopyTo(padded, 0);
        for (var i = args.Length; i < padded.Length; i++)
        {
            padded[i] = JsValue.Undefined;
        }

        return padded;
    }

    private int Handle(object value)
    {
        _handles.Add(value);
        return _handles.Count - 1;
    }

    private T Get<T>(JsValue handle) => _handles[I(handle)] is T value ? value : throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");

    private JsValue Channels(float[][] channels) =>
        _engine.Intrinsics.Array.Construct([.. channels.Select(c => (JsValue)_engine.Intrinsics.Float32Array.Construct(c))]);

    private static JintRealm.JintCallback Callback(JsValue function) => new(function, [], null);

    private static int I(JsValue value) => TypeConverter.ToInt32(value);

    private static float F(JsValue value) => (float)TypeConverter.ToNumber(value);

    private static double D(JsValue value) => TypeConverter.ToNumber(value);

    // Parsed once per process: every document's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const KEY = Symbol('internal');
          const H = new WeakMap();
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, configurable: true, enumerable: false });
          const handler = (proto, type) => {
            const slot = Symbol(type);
            Object.defineProperty(proto, 'on' + type, {
              get() { return this[slot] ?? null; },
              set(fn) {
                if (this[slot]) this.removeEventListener(type, this[slot]);
                this[slot] = typeof fn === 'function' ? fn : null;
                if (this[slot]) this.addEventListener(type, this[slot]);
              },
              configurable: true, enumerable: true,
            });
          };
          const finite = (v, what) => { const n = Number(v); if (!Number.isFinite(n)) throw new TypeError(`Failed to set the '${what}' property: The provided float value is non-finite.`); return n; };
          const self = (o) => { const h = H.get(o); if (h === undefined) throw new TypeError('Illegal invocation'); return h; };

          class AudioBuffer {
            constructor(options) {
              if (options === undefined || options === null || typeof options !== 'object') throw new TypeError("Failed to construct 'AudioBuffer': 1 argument required, but only 0 present.");
              const channels = options.numberOfChannels === undefined ? 1 : Number(options.numberOfChannels) >>> 0;
              if (options.length === undefined) throw new TypeError("Failed to construct 'AudioBuffer': Failed to read the 'length' property from 'AudioBufferOptions': Required member is undefined.");
              if (options.sampleRate === undefined) throw new TypeError("Failed to construct 'AudioBuffer': Failed to read the 'sampleRate' property from 'AudioBufferOptions': Required member is undefined.");
              const length = Number(options.length) >>> 0;
              const rate = Number(options.sampleRate);
              if (channels < 1 || channels > 32) throw new DOMException(`Failed to construct 'AudioBuffer': The number of channels provided (${channels}) is outside the range [1, 32].`, 'NotSupportedError');
              if (length < 1) throw new DOMException(`Failed to construct 'AudioBuffer': The number of frames provided (${length}) is less than or equal to the minimum bound (0).`, 'NotSupportedError');
              if (!(rate >= 3000 && rate <= 768000)) throw new DOMException(`Failed to construct 'AudioBuffer': The sample rate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              H.set(this, { rate, length, data: Array.from({ length: channels }, () => new Float32Array(length)) });
            }
            static wrap(rate, data) {
              const b = Object.create(AudioBuffer.prototype);
              H.set(b, { rate, length: data.length ? data[0].length : 0, data });
              return b;
            }
            get sampleRate() { return self(this).rate; }
            get length() { return self(this).length; }
            get duration() { const h = self(this); return h.length / h.rate; }
            get numberOfChannels() { return self(this).data.length; }
            getChannelData(channel) {
              const h = self(this);
              channel = Number(channel) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'getChannelData' on 'AudioBuffer': channel index (${channel}) exceeds number of channels (${h.data.length})`, 'IndexSizeError');
              return h.data[channel];
            }
            copyFromChannel(destination, channel, start = 0) {
              const h = self(this);
              if (!(destination instanceof Float32Array)) throw new TypeError("Failed to execute 'copyFromChannel' on 'AudioBuffer': parameter 1 is not of type 'Float32Array'.");
              channel = Number(channel) >>> 0; start = Number(start) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'copyFromChannel' on 'AudioBuffer': The channelNumber provided (${channel}) is outside the range [0, ${h.data.length - 1}].`, 'IndexSizeError');
              if (start < h.length) destination.set(h.data[channel].subarray(start, start + destination.length));
            }
            copyToChannel(source, channel, start = 0) {
              const h = self(this);
              if (!(source instanceof Float32Array)) throw new TypeError("Failed to execute 'copyToChannel' on 'AudioBuffer': parameter 1 is not of type 'Float32Array'.");
              channel = Number(channel) >>> 0; start = Number(start) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'copyToChannel' on 'AudioBuffer': The channelNumber provided (${channel}) is outside the range [0, ${h.data.length - 1}].`, 'IndexSizeError');
              if (start < h.length) h.data[channel].set(source.subarray(0, h.length - start), start);
            }
          }

          class PeriodicWave {
            constructor(context, options = {}) {
              if (!(context instanceof BaseAudioContext)) throw new TypeError("Failed to construct 'PeriodicWave': parameter 1 is not of type 'BaseAudioContext'.");
              let real = options.real, imag = options.imag;
              if (real !== undefined && imag !== undefined && real.length !== imag.length) throw new DOMException(`Failed to construct 'PeriodicWave': real and imag lengths must match (${real.length} != ${imag.length}).`, 'IndexSizeError');
              const n = real?.length ?? imag?.length ?? 2;
              if (n < 2) throw new DOMException(`Failed to construct 'PeriodicWave': The length of the coefficient arrays (${n}) must be at least 2.`, 'IndexSizeError');
              real = real === undefined ? new Float32Array(n) : Float32Array.from(real);
              imag = imag === undefined ? (() => { const a = new Float32Array(n); if (options.real === undefined) a[1] = 1; return a; })() : Float32Array.from(imag);
              H.set(this, { real, imag, disableNormalization: !!options.disableNormalization });
            }
          }

          class AudioParam {
            constructor(key, handle) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              const [d, min, max] = native.p(handle, 'info');
              H.set(this, { handle, d, min, max });
            }
            get value() { return native.p(self(this).handle, 'value'); }
            set value(v) { native.p(self(this).handle, 'setValue', finite(v, 'value')); }
            get defaultValue() { return self(this).d; }
            get minValue() { return self(this).min; }
            get maxValue() { return self(this).max; }
            get automationRate() { return native.p(self(this).handle, 'rate'); }
            set automationRate(v) { if (v === 'a-rate' || v === 'k-rate') native.p(self(this).handle, 'setRate', v); }
            setValueAtTime(v, t) { native.p(self(this).handle, 'setValueAtTime', finite(v, 'value'), t); return this; }
            linearRampToValueAtTime(v, t) { native.p(self(this).handle, 'linearRampToValueAtTime', finite(v, 'value'), t); return this; }
            exponentialRampToValueAtTime(v, t) { native.p(self(this).handle, 'exponentialRampToValueAtTime', finite(v, 'value'), t); return this; }
            setTargetAtTime(v, t, c) { native.p(self(this).handle, 'setTargetAtTime', finite(v, 'target'), t, c); return this; }
            setValueCurveAtTime(values, t, d) {
              const curve = Float32Array.from(values, (x) => { if (!Number.isFinite(x)) throw new TypeError("Failed to execute 'setValueCurveAtTime' on 'AudioParam': The provided float value is non-finite."); return x; });
              native.p(self(this).handle, 'setValueCurveAtTime', curve, t, d);
              return this;
            }
            cancelScheduledValues(t) { native.p(self(this).handle, 'cancelScheduledValues', t); return this; }
            cancelAndHoldAtTime(t) { native.p(self(this).handle, 'cancelAndHoldAtTime', t); return this; }
          }

          class AudioListener {
            constructor(key, graph) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              for (const name of ['positionX', 'positionY', 'positionZ', 'forwardX', 'forwardY', 'forwardZ', 'upX', 'upY', 'upZ']) {
                Object.defineProperty(this, name, { value: new AudioParam(KEY, native.listener(graph, name)), enumerable: true });
              }
            }
            setPosition(x, y, z) { this.positionX.value = x; this.positionY.value = y; this.positionZ.value = z; }
            setOrientation(x, y, z, ux, uy, uz) { this.forwardX.value = x; this.forwardY.value = y; this.forwardZ.value = z; this.upX.value = ux; this.upY.value = uy; this.upZ.value = uz; }
          }

          const nodes = new Map();
          class AudioNode extends EventTarget {
            constructor(key, context, handle) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              const [id, inputs, outputs] = native.info(handle);
              H.set(this, { handle, context, inputs, outputs });
              nodes.set(`${self(context).graph}:${id}`, new WeakRef(this));
            }
            get context() { return self(this).context; }
            get numberOfInputs() { return self(this).inputs; }
            get numberOfOutputs() { return self(this).outputs; }
            get channelCount() { return native.channel(self(this).handle, 'channelCount'); }
            set channelCount(v) { native.channel(self(this).handle, 'channelCount', v); }
            get channelCountMode() { return native.channel(self(this).handle, 'channelCountMode'); }
            set channelCountMode(v) { if (['max', 'clamped-max', 'explicit'].includes(v)) native.channel(self(this).handle, 'channelCountMode', v); }
            get channelInterpretation() { return native.channel(self(this).handle, 'channelInterpretation'); }
            set channelInterpretation(v) { if (v === 'speakers' || v === 'discrete') native.channel(self(this).handle, 'channelInterpretation', v); }
            connect(destination, output = 0, input = 0) {
              const h = self(this);
              if (destination instanceof AudioNode) {
                if (self(destination).context !== h.context) throw new DOMException("Failed to execute 'connect' on 'AudioNode': cannot connect to an AudioNode belonging to a different audio context.", 'InvalidAccessError');
                native.connect(h.handle, self(destination).handle, Number(output) >>> 0, Number(input) >>> 0);
                return destination;
              }
              if (destination instanceof AudioParam) {
                native.connect(h.handle, self(destination).handle, Number(output) >>> 0, 0);
                return undefined;
              }
              throw new TypeError("Failed to execute 'connect' on 'AudioNode': Overload resolution failed.");
            }
            disconnect(destination, output, input) {
              const h = self(this);
              if (typeof destination === 'number') { output = destination; destination = undefined; }
              const target = destination === undefined ? -1 : self(destination).handle;
              const out = output === undefined ? -1 : Number(output) >>> 0;
              if (out >= 0 && out >= h.outputs) throw new DOMException(`Failed to execute 'disconnect' on 'AudioNode': The output index provided (${out}) is outside the range [0, ${h.outputs - 1}].`, 'IndexSizeError');
              const into = input === undefined ? -1 : Number(input) >>> 0;
              if (into >= 0 && destination instanceof AudioNode && into >= self(destination).inputs) throw new DOMException(`Failed to execute 'disconnect' on 'AudioNode': The input index provided (${into}) is outside the range.`, 'IndexSizeError');
              if (!native.disconnect(h.handle, target, out, into)) throw new DOMException("Failed to execute 'disconnect' on 'AudioNode': the given destination is not connected.", 'InvalidAccessError');
            }
          }

          const param = (node, name) => new AudioParam(KEY, native.param(self(node).handle, name));
          const params = (node, names) => { for (const name of names) Object.defineProperty(node, name, { value: param(node, name), enumerable: true }); };
          const number = (proto, name, read = (v) => Number(v)) => Object.defineProperty(proto, name, {
            get() { return native.getN(self(this).handle, name); },
            set(v) { native.setN(self(this).handle, name, read(v)); }, enumerable: true, configurable: true,
          });
          const text = (proto, name, values) => Object.defineProperty(proto, name, {
            get() { return native.getT(self(this).handle, name); },
            set(v) { if (values.includes(v)) native.setT(self(this).handle, name, v); }, enumerable: true, configurable: true,
          });
          const make = (context, kind, extra = []) => {
            if (!(context instanceof BaseAudioContext)) throw new TypeError(`Failed to construct '${kind}Node': parameter 1 is not of type 'BaseAudioContext'.`);
            return native.node(self(context).graph, kind, ...extra);
          };
          const apply = (node, options, names) => {
            if (options === undefined || options === null) return;
            if (options.channelCount !== undefined) node.channelCount = options.channelCount;
            if (options.channelCountMode !== undefined) node.channelCountMode = options.channelCountMode;
            if (options.channelInterpretation !== undefined) node.channelInterpretation = options.channelInterpretation;
            for (const name of names) {
              if (options[name] === undefined) continue;
              if (node[name] instanceof AudioParam) node[name].value = options[name];
              else node[name] = options[name];
            }
          };

          class AudioDestinationNode extends AudioNode {
            get maxChannelCount() { return self(self(this).context).channels; }
          }

          class AudioScheduledSourceNode extends AudioNode {
            start(when = 0, offset, duration) {
              native.start(self(this).handle, when, offset ?? 0, duration);
            }
            stop(when = 0) { native.stop(self(this).handle, when); }
          }
          handler(AudioScheduledSourceNode.prototype, 'ended');

          class GainNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'Gain')); params(this, ['gain']); apply(this, options, ['gain']); }
          }
          class OscillatorNode extends AudioScheduledSourceNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Oscillator'));
              params(this, ['frequency', 'detune']);
              if (options?.type === 'custom' && !options.periodicWave) throw new DOMException("Failed to construct 'OscillatorNode': A PeriodicWave must be specified if the type is set to \"custom\"", 'InvalidStateError');
              if (options?.periodicWave) this.setPeriodicWave(options.periodicWave);
              else if (options?.type) this.type = options.type;
              apply(this, options, ['frequency', 'detune']);
            }
            get type() { return native.getT(self(this).handle, 'type'); }
            set type(v) { if (['sine', 'square', 'sawtooth', 'triangle', 'custom'].includes(v)) native.setT(self(this).handle, 'type', v); }
            setPeriodicWave(wave) {
              const w = H.get(wave);
              if (!(wave instanceof PeriodicWave) || !w) throw new TypeError("Failed to execute 'setPeriodicWave' on 'OscillatorNode': parameter 1 is not of type 'PeriodicWave'.");
              native.wave(self(this).handle, w.real, w.imag, w.disableNormalization);
            }
          }
          const bufferOf = (node, value, what) => {
            if (value !== null && !(value instanceof AudioBuffer)) throw new TypeError(`Failed to set the 'buffer' property on '${what}': The provided value is not of type 'AudioBuffer'.`);
            const b = value === null ? null : self(value);
            native.buffer(self(node).handle, b === null ? null : b.data, b === null ? 0 : b.rate);
            self(node).buffer = value;
          };
          class AudioBufferSourceNode extends AudioScheduledSourceNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'AudioBufferSource'));
              params(this, ['playbackRate', 'detune']);
              self(this).buffer = null;
              if (options?.buffer !== undefined) this.buffer = options.buffer;
              apply(this, options, ['playbackRate', 'detune', 'loop', 'loopStart', 'loopEnd']);
            }
            get buffer() { return self(this).buffer; }
            set buffer(v) { bufferOf(this, v, 'AudioBufferSourceNode'); }
            start(when = 0, offset = 0, duration) {
              if (duration !== undefined && !(Number(duration) >= 0)) throw new RangeError(`Failed to execute 'start' on 'AudioBufferSourceNode': The duration provided (${duration}) is less than the minimum bound (0).`);
              native.start(self(this).handle, when, offset, duration);
            }
          }
          Object.defineProperty(AudioBufferSourceNode.prototype, 'loop', { get() { return native.getN(self(this).handle, 'loop') !== 0; }, set(v) { native.setN(self(this).handle, 'loop', v ? 1 : 0); }, enumerable: true, configurable: true });
          number(AudioBufferSourceNode.prototype, 'loopStart');
          number(AudioBufferSourceNode.prototype, 'loopEnd');
          class ConstantSourceNode extends AudioScheduledSourceNode {
            constructor(context, options) { super(KEY, context, make(context, 'ConstantSource')); params(this, ['offset']); apply(this, options, ['offset']); }
          }
          class BiquadFilterNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'BiquadFilter'));
              params(this, ['frequency', 'detune', 'Q', 'gain']);
              apply(this, options, ['type', 'frequency', 'detune', 'Q', 'gain']);
            }
            getFrequencyResponse(frequencies, magnitude, phase) {
              if (magnitude.length < frequencies.length || phase.length < frequencies.length) throw new DOMException("Failed to execute 'getFrequencyResponse' on 'BiquadFilterNode': The arrays must be at least as long as frequencyHz.", 'InvalidAccessError');
              const [m, p] = native.response(self(this).handle, frequencies);
              magnitude.set(m); phase.set(p);
            }
          }
          text(BiquadFilterNode.prototype, 'type', ['lowpass', 'highpass', 'bandpass', 'lowshelf', 'highshelf', 'peaking', 'notch', 'allpass']);
          class IIRFilterNode extends AudioNode {
            constructor(context, options) {
              if (!options || options.feedforward === undefined || options.feedback === undefined) throw new TypeError("Failed to construct 'IIRFilterNode': Required member is undefined.");
              super(KEY, context, make(context, 'IIRFilter', [undefined, undefined, Array.from(options.feedforward, Number), Array.from(options.feedback, Number)]));
              apply(this, options, []);
            }
            getFrequencyResponse(frequencies, magnitude, phase) {
              if (magnitude.length < frequencies.length || phase.length < frequencies.length) throw new DOMException("Failed to execute 'getFrequencyResponse' on 'IIRFilterNode': The arrays must be at least as long as frequencyHz.", 'InvalidAccessError');
              const [m, p] = native.response(self(this).handle, frequencies);
              magnitude.set(m); phase.set(p);
            }
          }
          class DelayNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Delay', [undefined, options?.maxDelayTime ?? 1]));
              params(this, ['delayTime']);
              apply(this, options, ['delayTime']);
            }
          }
          class DynamicsCompressorNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'DynamicsCompressor'));
              params(this, ['threshold', 'knee', 'ratio', 'attack', 'release']);
              apply(this, options, ['threshold', 'knee', 'ratio', 'attack', 'release']);
            }
            get reduction() { return native.getN(self(this).handle, 'reduction'); }
          }
          class ConvolverNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Convolver'));
              self(this).buffer = null;
              if (options?.disableNormalization) this.normalize = false;
              if (options?.buffer !== undefined && options.buffer !== null) this.buffer = options.buffer;
              apply(this, options, []);
            }
            get buffer() { return self(this).buffer; }
            set buffer(v) { bufferOf(this, v, 'ConvolverNode'); }
            get normalize() { return native.getN(self(this).handle, 'normalize') !== 0; }
            set normalize(v) { native.setN(self(this).handle, 'normalize', v ? 1 : 0); }
          }
          class WaveShaperNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'WaveShaper'));
              self(this).curve = null;
              apply(this, options, ['curve', 'oversample']);
            }
            get curve() { return self(this).curve; }
            set curve(v) {
              const curve = v === null ? null : Float32Array.from(v);
              native.curve(self(this).handle, curve);
              self(this).curve = curve;
            }
          }
          text(WaveShaperNode.prototype, 'oversample', ['none', '2x', '4x']);
          class StereoPannerNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'StereoPanner')); params(this, ['pan']); apply(this, options, ['pan']); }
          }
          class PannerNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Panner'));
              params(this, ['positionX', 'positionY', 'positionZ', 'orientationX', 'orientationY', 'orientationZ']);
              apply(this, options, ['panningModel', 'distanceModel', 'positionX', 'positionY', 'positionZ', 'orientationX', 'orientationY', 'orientationZ',
                'refDistance', 'maxDistance', 'rolloffFactor', 'coneInnerAngle', 'coneOuterAngle', 'coneOuterGain']);
            }
            setPosition(x, y, z) { this.positionX.value = x; this.positionY.value = y; this.positionZ.value = z; }
            setOrientation(x, y, z) { this.orientationX.value = x; this.orientationY.value = y; this.orientationZ.value = z; }
          }
          text(PannerNode.prototype, 'panningModel', ['equalpower', 'HRTF']);
          text(PannerNode.prototype, 'distanceModel', ['linear', 'inverse', 'exponential']);
          for (const name of ['refDistance', 'maxDistance', 'rolloffFactor', 'coneInnerAngle', 'coneOuterAngle', 'coneOuterGain']) number(PannerNode.prototype, name);
          class AnalyserNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Analyser'));
              if (options?.minDecibels !== undefined && options?.maxDecibels !== undefined && Number(options.minDecibels) >= Number(options.maxDecibels)) {
                throw new DOMException("Failed to construct 'AnalyserNode': minDecibels must be less than maxDecibels.", 'IndexSizeError');
              }
              if (options?.maxDecibels !== undefined) { this.maxDecibels = Math.max(options.maxDecibels, this.minDecibels + 1e-9); }
              apply(this, options, ['fftSize', 'minDecibels', 'maxDecibels', 'smoothingTimeConstant']);
            }
            get frequencyBinCount() { return native.getN(self(this).handle, 'frequencyBinCount'); }
            getFloatFrequencyData(array) { array.set(native.analyse(self(this).handle, 'floatFrequency', Math.min(array.length, this.frequencyBinCount))); }
            getByteFrequencyData(array) { array.set(native.analyse(self(this).handle, 'byteFrequency', Math.min(array.length, this.frequencyBinCount))); }
            getFloatTimeDomainData(array) { array.set(native.analyse(self(this).handle, 'floatTime', Math.min(array.length, this.fftSize))); }
            getByteTimeDomainData(array) { array.set(native.analyse(self(this).handle, 'byteTime', Math.min(array.length, this.fftSize))); }
          }
          for (const name of ['fftSize', 'minDecibels', 'maxDecibels', 'smoothingTimeConstant']) number(AnalyserNode.prototype, name);
          class ChannelSplitterNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'ChannelSplitter', [options?.numberOfOutputs ?? 6])); apply(this, options, []); }
          }
          class ChannelMergerNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'ChannelMerger', [options?.numberOfInputs ?? 6])); apply(this, options, []); }
          }

          const ended = (graphRef) => (id) => {
            const node = nodes.get(`${graphRef()}:${id}`)?.deref();
            if (node) node.dispatchEvent(new Event('ended'));
          };

          class BaseAudioContext extends EventTarget {
            constructor(key, graph, channels) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              H.set(this, { graph, channels });
              const h = self(this);
              h.destination = new AudioDestinationNode(KEY, this, native.destination(graph));
              h.listener = new AudioListener(KEY, graph);
            }
            get destination() { return self(this).destination; }
            get listener() { return self(this).listener; }
            get sampleRate() { return native.rate(self(this).graph); }
            get currentTime() { return native.time(self(this).graph); }
            get state() { return self(this).state; }
            createGain() { return new GainNode(this); }
            createOscillator() { return new OscillatorNode(this); }
            createBufferSource() { return new AudioBufferSourceNode(this); }
            createConstantSource() { return new ConstantSourceNode(this); }
            createBiquadFilter() { return new BiquadFilterNode(this); }
            createIIRFilter(feedforward, feedback) { return new IIRFilterNode(this, { feedforward, feedback }); }
            createDelay(maxDelayTime = 1) { return new DelayNode(this, { maxDelayTime }); }
            createDynamicsCompressor() { return new DynamicsCompressorNode(this); }
            createConvolver() { return new ConvolverNode(this); }
            createWaveShaper() { return new WaveShaperNode(this); }
            createStereoPanner() { return new StereoPannerNode(this); }
            createPanner() { return new PannerNode(this); }
            createAnalyser() { return new AnalyserNode(this); }
            createChannelSplitter(numberOfOutputs = 6) { return new ChannelSplitterNode(this, { numberOfOutputs }); }
            createChannelMerger(numberOfInputs = 6) { return new ChannelMergerNode(this, { numberOfInputs }); }
            createBuffer(numberOfChannels, length, sampleRate) { return new AudioBuffer({ numberOfChannels, length, sampleRate }); }
            createPeriodicWave(real, imag, constraints = {}) { return new PeriodicWave(this, { real, imag, disableNormalization: constraints.disableNormalization }); }
            decodeAudioData(data, success, failure) {
              const rate = this.sampleRate;
              return new Promise((resolve, reject) => {
                const fail = (error) => { if (typeof failure === 'function') failure(error); reject(error); };
                if (!(data instanceof ArrayBuffer)) { fail(new TypeError("Failed to execute 'decodeAudioData' on 'BaseAudioContext': parameter 1 is not of type 'ArrayBuffer'.")); return; }
                if (data.detached) { fail(new DOMException("Failed to execute 'decodeAudioData' on 'BaseAudioContext': Cannot decode detached ArrayBuffer", 'DataCloneError')); return; }
                const bytes = new Uint8Array(data.slice(0));
                try { structuredClone(data, { transfer: [data] }); } catch (e) { }
                const started = native.decode(bytes, rate, (channels) => {
                  if (channels === null) { fail(new DOMException('Unable to decode audio data', 'EncodingError')); return; }
                  const buffer = AudioBuffer.wrap(rate, channels);
                  if (typeof success === 'function') success(buffer);
                  resolve(buffer);
                });
                if (!started) fail(new DOMException('Unable to decode audio data', 'EncodingError'));
              });
            }
          }
          handler(BaseAudioContext.prototype, 'statechange');

          class AudioContext extends BaseAudioContext {
            constructor(options = {}) {
              let graphHandle = -1;
              const rate = options?.sampleRate;
              if (rate !== undefined && !(Number(rate) >= 3000 && Number(rate) <= 768000)) throw new DOMException(`Failed to construct 'AudioContext': The hardware sample rate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              let target = null;
              const context = native.context(rate === undefined ? undefined : Number(rate), (state) => {
                if (!target) return;
                self(target).state = state;
                target.dispatchEvent(new Event('statechange'));
              }, (id) => ended(() => graphHandle)(id));
              if (context < 0) throw new DOMException("Failed to construct 'AudioContext': Web Audio is not available.", 'NotSupportedError');
              graphHandle = native.graphOf(context);
              super(KEY, graphHandle, 2);
              target = this;
              self(this).context = context;
              self(this).state = native.state(context);
            }
            get baseLatency() { return native.latency(self(this).context, 'base'); }
            get outputLatency() { return native.latency(self(this).context, 'output'); }
            get sinkId() { return ''; }
            getOutputTimestamp() { return { contextTime: this.currentTime, performanceTime: performance.now() }; }
            change(what) {
              const h = self(this);
              if (h.state === 'closed') {
                return Promise.reject(new DOMException(`Failed to execute '${what}' on 'AudioContext': Cannot ${what} a closed AudioContext.`, 'InvalidStateError'));
              }
              if (what === 'close') h.closing = true;
              return new Promise((resolve) => native.change(h.context, what, () => resolve()));
            }
            resume() { return self(this).closing ? Promise.reject(new DOMException("Failed to execute 'resume' on 'AudioContext': Cannot resume a context that is being closed or has already been closed.", 'InvalidStateError')) : this.change('resume'); }
            suspend() { return this.change('suspend'); }
            close() { return this.change('close'); }
            createMediaElementSource() { throw new DOMException('Media element sources are not supported.', 'NotSupportedError'); }
            createMediaStreamSource() { throw new DOMException('Media stream sources are not supported.', 'NotSupportedError'); }
            createMediaStreamDestination() { throw new DOMException('Media stream destinations are not supported.', 'NotSupportedError'); }
          }

          class OfflineAudioCompletionEvent extends Event {
            constructor(type, init) {
              super(type, init);
              if (!init || !(init.renderedBuffer instanceof AudioBuffer)) throw new TypeError("Failed to construct 'OfflineAudioCompletionEvent': Required member is undefined.");
              Object.defineProperty(this, 'renderedBuffer', { value: init.renderedBuffer, enumerable: true });
            }
          }

          class OfflineAudioContext extends BaseAudioContext {
            constructor(channels, length, sampleRate) {
              const options = typeof channels === 'object' && channels !== null ? channels : { numberOfChannels: channels, length, sampleRate };
              if (arguments.length === 0) throw new TypeError("Failed to construct 'OfflineAudioContext': 1 argument required, but only 0 present.");
              const n = options.numberOfChannels === undefined ? 1 : Number(options.numberOfChannels) >>> 0;
              const frames = Number(options.length) >>> 0;
              const rate = Number(options.sampleRate);
              if (n < 1 || n > 32) throw new DOMException(`Failed to construct 'OfflineAudioContext': The number of channels provided (${n}) is outside the range [1, 32].`, 'NotSupportedError');
              if (frames < 1) throw new DOMException(`Failed to construct 'OfflineAudioContext': The number of frames provided (${frames}) is less than the minimum bound (1).`, 'NotSupportedError');
              if (!(rate >= 3000 && rate <= 768000)) throw new DOMException(`Failed to construct 'OfflineAudioContext': The sampleRate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              let graphHandle = -1;
              graphHandle = native.offline(n, rate, (id) => ended(() => graphHandle)(id));
              if (graphHandle < 0) throw new DOMException("Failed to construct 'OfflineAudioContext': Web Audio is not available.", 'NotSupportedError');
              super(KEY, graphHandle, n);
              Object.assign(self(this), { length: frames, state: 'suspended', started: false });
            }
            get length() { return self(this).length; }
            startRendering() {
              const h = self(this);
              if (h.started) return Promise.reject(new DOMException("Failed to execute 'startRendering' on 'OfflineAudioContext': cannot call startRendering more than once", 'InvalidStateError'));
              h.started = true;
              h.state = 'running';
              this.dispatchEvent(new Event('statechange'));
              return new Promise((resolve, reject) => {
                const started = native.render(h.graph, h.length, (channels) => {
                  if (channels === null) { reject(new DOMException('Rendering failed.', 'InvalidStateError')); return; }
                  const buffer = AudioBuffer.wrap(this.sampleRate, channels);
                  h.state = 'closed';
                  this.dispatchEvent(new Event('statechange'));
                  this.dispatchEvent(new OfflineAudioCompletionEvent('complete', { renderedBuffer: buffer }));
                  resolve(buffer);
                });
                if (!started) reject(new DOMException('Rendering failed.', 'InvalidStateError'));
              });
            }
            resume() { return Promise.reject(new DOMException("Failed to execute 'resume' on 'OfflineAudioContext': cannot resume an offline context that has not started.", 'InvalidStateError')); }
            suspend() { return Promise.reject(new DOMException("Failed to execute 'suspend' on 'OfflineAudioContext': suspending an offline context is not supported.", 'NotSupportedError')); }
          }
          handler(OfflineAudioContext.prototype, 'complete');

          for (const [name, value] of Object.entries({
            BaseAudioContext, AudioContext, OfflineAudioContext, OfflineAudioCompletionEvent, AudioBuffer, PeriodicWave, AudioParam, AudioListener,
            AudioNode, AudioDestinationNode, AudioScheduledSourceNode, GainNode, OscillatorNode, AudioBufferSourceNode, ConstantSourceNode,
            BiquadFilterNode, IIRFilterNode, DelayNode, DynamicsCompressorNode, ConvolverNode, WaveShaperNode, StereoPannerNode, PannerNode,
            AnalyserNode, ChannelSplitterNode, ChannelMergerNode,
          })) define(name, value);
        })
        """;
}
