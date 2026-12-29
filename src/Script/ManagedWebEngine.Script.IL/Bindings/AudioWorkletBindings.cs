using System.Runtime.InteropServices;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The AudioWorkletGlobalScope of a worklet realm (#1511, #1571): the JavaScript of <see cref="AudioWorkletScript"/>, the same
/// Jint runs, over native functions on the host's <see cref="ScriptAudioWorkletScope"/>, and the processors the host makes
/// through <see cref="ScriptAudioWorkletScope.CreateProcessor"/>, each call a job of the realm under its limits
/// (<see cref="Realm.Invoke"/>). Rendering thread of the context only.
/// </summary>
internal sealed class AudioWorkletBindings
{
    private readonly Realm _realm;
    private JsFunction? _make;
    private JsFunction? _process;

    public AudioWorkletBindings(Realm realm, ScriptAudioWorkletScope scope)
    {
        _realm = realm;
        var native = new JsObject(realm.ObjectPrototype);
        void Fn(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => body(args)), PropertyFlags.All));

        // register(name, descriptors): each descriptor [name, defaultValue, minValue, maxValue, a-rate], checked by the script.
        Fn("register", args =>
        {
            var descriptors = WebIdl.Sequence(WebIdl.Arg(args, 1), d =>
            {
                var item = WebIdl.Sequence(d, value => value, "AudioParamDescriptor");
                return new AudioParamDescriptor(Operations.ToString(item[0]), (float)Operations.ToNumber(item[1]),
                    (float)Operations.ToNumber(item[2]), (float)Operations.ToNumber(item[3]), Operations.ToBoolean(item[4]));
            }, "registerProcessor");
            scope.Registered(Operations.ToString(WebIdl.Arg(args, 0)), descriptors);
            return Undefined.Value;
        });
        Fn("rate", _ => (double)scope.SampleRate);
        Fn("frame", _ => (double)scope.CurrentFrame);
        Fn("bind", args =>
        {
            (_make, _process) = (WebIdl.Arg(args, 0) as JsFunction, WebIdl.Arg(args, 1) as JsFunction);
            return Undefined.Value;
        });
        realm.RunBindingScript(AudioWorkletScript.Source, AudioWorkletScript.SourceUrl, [native]);
        scope.CreateProcessor = Create;
    }

    private (IScriptAudioProcessor? Processor, ScriptResult Result) Create(string name, StructuredData data)
    {
        object? instance = null;
        var result = _realm.Invoke(_realm.CallbackOf(_ =>
        {
            var value = _realm.DeserializeValue(data, out object[] _);
            instance = _make!.Call(Undefined.Value, [name, Operations.Get(value, "options"), Operations.Get(value, "port")]);
            return Undefined.Value;
        }));
        return (result.Succeeded && instance is JsObject processor ? new Processor(this, processor) : null, result);
    }

    private sealed class Processor(AudioWorkletBindings owner, JsObject instance) : IScriptAudioProcessor
    {
        public ScriptResult Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters, out bool keepAlive)
        {
            var realm = owner._realm;
            var keep = false;
            var result = realm.Invoke(realm.CallbackOf(_ =>
            {
                var ins = Lists(inputs, copy: true);
                var outs = Lists(outputs, copy: false);
                var values = new JsObject(realm.ObjectPrototype);
                foreach (var (name, data) in parameters)
                {
                    values.DefineOwn(name, new PropertySlot(Float32(data), PropertyFlags.All));
                }

                keep = Operations.ToBoolean(owner._process!.Call(Undefined.Value, [instance, ins, outs, values]));

                // process() wrote into the Float32Arrays it got; they are copies, so their samples go back.
                for (var o = 0; o < outputs.Length; o++)
                {
                    for (var c = 0; c < outputs[o].Length; c++)
                    {
                        if (Operations.Get(outs, Key(o)) is JsArray list && Operations.Get(list, Key(c)) is JsTypedArray { Kind: ElementKind.Float32 } written)
                        {
                            var samples = MemoryMarshal.Cast<byte, float>(written.Buffer.Data.AsSpan(written.ByteOffset, written.Length * 4));
                            samples[..Math.Min(samples.Length, outputs[o][c].Length)].CopyTo(outputs[o][c]);
                        }
                    }
                }

                return Undefined.Value;
            }));
            keepAlive = keep;
            return result;

            object Lists(float[][][] buses, bool copy) =>
                Runtime.CreateArray([.. buses.Select(channels => Runtime.CreateArray([.. channels.Select(c => (object)Float32(copy ? c : new float[c.Length]))]))]);

            JsTypedArray Float32(float[] samples) => realm.NewTypedArray(ElementKind.Float32, MemoryMarshal.AsBytes(samples.AsSpan()));

            static string Key(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
