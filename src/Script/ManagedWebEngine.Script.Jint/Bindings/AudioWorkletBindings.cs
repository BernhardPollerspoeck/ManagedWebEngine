using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The AudioWorkletGlobalScope of a worklet realm (#1511): the engine-neutral JavaScript of <see cref="AudioWorkletScript"/>
/// over native functions on the host's <see cref="ScriptAudioWorkletScope"/>, and the processors the host makes through
/// <see cref="ScriptAudioWorkletScope.CreateProcessor"/>, each call under the realm's limits (<see cref="JintRealm.Invoke"/>).
/// </summary>
internal sealed class AudioWorkletBindings
{
    private readonly Engine _engine;
    private readonly JintRealm _realm;
    private JsValue _make = JsValue.Undefined;
    private JsValue _process = JsValue.Undefined;

    public AudioWorkletBindings(Engine engine, JintRealm realm, ScriptAudioWorkletScope scope)
    {
        _engine = engine;
        _realm = realm;
        var native = new JsObject(engine);
        native.Set("register", new ClrFunction(engine, "register", (_, args) =>
        {
            var descriptors = args[1].AsArray().Select(d =>
            {
                var item = d.AsArray();
                return new AudioParamDescriptor(TypeConverter.ToString(item[0]), (float)TypeConverter.ToNumber(item[1]),
                    (float)TypeConverter.ToNumber(item[2]), (float)TypeConverter.ToNumber(item[3]), TypeConverter.ToBoolean(item[4]));
            }).ToList();
            scope.Registered(TypeConverter.ToString(args[0]), descriptors);
            return JsValue.Undefined;
        }));
        native.Set("rate", new ClrFunction(engine, "rate", (_, _) => scope.SampleRate));
        native.Set("frame", new ClrFunction(engine, "frame", (_, _) => scope.CurrentFrame));
        native.Set("bind", new ClrFunction(engine, "bind", (_, args) =>
        {
            (_make, _process) = (args[0], args[1]);
            return JsValue.Undefined;
        }));
        engine.Call(engine.Evaluate(Prepared), native);
        scope.CreateProcessor = Create;
    }

    private (IScriptAudioProcessor? Processor, ScriptResult Result) Create(string name, StructuredData data)
    {
        JsValue instance = JsValue.Undefined;
        var result = _realm.Invoke(new JintRealm.JintCallback(JsValue.Undefined, [], null)
        {
            Native = _ =>
            {
                var value = _realm.DeserializeValue(data, out JsValue[] _).AsObject();
                instance = _engine.Call(_make, name, value.Get("options"), value.Get("port"));
            },
        });
        return (result.Succeeded && instance is ObjectInstance ? new Processor(this, instance) : null, result);
    }

    private sealed class Processor(AudioWorkletBindings owner, JsValue instance) : IScriptAudioProcessor
    {
        public ScriptResult Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters, out bool keepAlive)
        {
            var engine = owner._engine;
            var keep = false;
            var result = owner._realm.Invoke(new JintRealm.JintCallback(JsValue.Undefined, [], null)
            {
                Native = _ =>
                {
                    var ins = Lists(inputs, copy: true);
                    var outs = Lists(outputs, copy: false);
                    var values = new JsObject(engine);
                    foreach (var (name, data) in parameters)
                    {
                        values.Set(name, engine.Intrinsics.Float32Array.Construct(data));
                    }

                    keep = TypeConverter.ToBoolean(engine.Call(owner._process, instance, ins, outs, values));

                    // process() wrote into the Float32Arrays it got; they are copies, so their samples go back.
                    for (var o = 0; o < outputs.Length; o++)
                    {
                        for (var c = 0; c < outputs[o].Length; c++)
                        {
                            if (outs.Get(o) is ObjectInstance list && list.Get(c).IsFloat32Array())
                            {
                                var written = list.Get(c).AsFloat32Array();
                                written.AsSpan(0, Math.Min(written.Length, outputs[o][c].Length)).CopyTo(outputs[o][c]);
                            }
                        }
                    }
                },
            });
            keepAlive = keep;
            return result;

            JsArray Lists(float[][][] buses, bool copy) =>
                new(engine, [.. buses.Select(channels => (JsValue)new JsArray(engine,
                    [.. channels.Select(c => (JsValue)engine.Intrinsics.Float32Array.Construct(copy ? c : new float[c.Length]))]))]);
        }
    }

    // Parsed once per process: every worklet realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(AudioWorkletScript.Source, AudioWorkletScript.SourceUrl);
}
