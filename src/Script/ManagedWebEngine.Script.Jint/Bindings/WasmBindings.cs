using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The JavaScript API of WebAssembly in window and worker realms (#1253): the <c>WebAssembly</c> namespace over the host's
/// <see cref="IWasmEngine"/>. The interfaces, the import object's reading and the promises are written in JavaScript
/// (<see cref="WasmScript"/>, shared with the own engine Script.IL, #1496); this class compiles, instantiates and converts
/// values (JS API, ToWebAssemblyValue and ToJSValue). Contract objects cross as opaque handle objects. Exported functions are JS functions of their own, one per function, and a
/// memory's buffer is an ArrayBuffer over the memory's own bytes (<see cref="IWasmMemory.Bytes"/>); a shared memory's is a
/// frozen SharedArrayBuffer over them (#1312), and its wait and notify instructions use Jint's Atomics waiters of the same
/// bytes (<see cref="JintSharedBuffers.WaiterList"/>). Every instance of the realm shares one interrupt, which the realm's
/// time limit requests.
/// </summary>
internal sealed class WasmBindings : IDisposable
{
    /// <summary>The script URL of the WebAssembly interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = WasmScript.SourceUrl;

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(WasmScript.Source, SourceUrl);

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly IWasmEngine _wasm;
    private readonly ScriptTimeLimit _timeLimit;
    private readonly TimeSpan? _callTimeout;
    // The WebAssembly time at the start of the outermost running call: its own limit counts from there.
    private long _callWasmMark;

    // Contract objects behind opaque handle objects of the script, and the one handle of each object.
    private readonly ConditionalWeakTable<ObjectInstance, object> _objects = new();
    private readonly ConditionalWeakTable<object, ObjectInstance> _handles = new();

    // Exported functions: one JS function per wasm function, and back (a JS function imported into a module).
    private readonly ConditionalWeakTable<IWasmFunction, JsValue> _functions = new();
    private readonly ConditionalWeakTable<ObjectInstance, IWasmFunction> _exported = new();

    // Opaque wrappers of GC references (any, eq, struct, array, ...), which JavaScript can only pass back.
    private readonly ConditionalWeakTable<object, ObjectInstance> _opaque = new();
    private readonly ConditionalWeakTable<ObjectInstance, object> _opaqueTargets = new();

    // The realm's interrupt, requested by the timer when a wasm call runs past the realm's time limit.
    private readonly WasmInterrupt _interrupt = new();
    private readonly Timer _timer;
    private int _wasmDepth;

    private readonly JsValue _wrapModule;
    private readonly JsValue _wrapException;

    // The JS API's own tag (JSTag): a JavaScript exception other than a WebAssembly.Exception crosses into WebAssembly as an
    // exception of this tag with the thrown value as its externref payload, so catch_all catches it (#1311).
    private readonly IWasmTag _jsTag;
    private readonly JsValue _wrapMemory;

    // A shared memory's SharedArrayBuffer of this realm (with the realm's SharedArrayBuffer prototype, which a realm that is not
    // cross-origin isolated no longer has on its global), and the memory length each buffer was made for.
    private readonly Func<byte[], uint, uint, ObjectInstance> _createSharedBuffer;
    private readonly ConditionalWeakTable<ObjectInstance, StrongBox<long>> _sharedLengths = new();

    // The script's WebAssembly objects (Module, Instance, Memory, Table, Global, Tag, Exception) and the contract object each
    // wraps: the structured clone and thrown exceptions look them up here, without calling into the script.
    private readonly ConditionalWeakTable<ObjectInstance, object> _wrappers = new();
    private readonly JsValue _rangeError;
    private JsValue _compileError = JsValue.Undefined;
    private JsValue _linkError = JsValue.Undefined;
    private JsValue _runtimeError = JsValue.Undefined;

    public WasmBindings(Engine engine, IScriptHost host, IWasmEngine wasm, ScriptTimeLimit timeLimit, TimeSpan? callTimeout,
        Func<byte[], uint, uint, ObjectInstance> createSharedBuffer)
    {
        _engine = engine;
        _createSharedBuffer = createSharedBuffer;
        _host = host;
        _wasm = wasm;
        _jsTag = wasm.CreateTag(new WasmTagType(new WasmFunctionType([WasmValueType.ExternRef], [])));
        _timeLimit = timeLimit;
        _callTimeout = callTimeout;
        _timer = new Timer(_ => _interrupt.Request());
        _rangeError = engine.Global.Get("RangeError");

        var native = new JsObject(engine);
        void Set(string name, Func<JsValue[], JsValue> body) => native.Set(name, new ClrFunction(engine, name, (_, args) => Call(body, args)));

        Set("errors", args =>
        {
            (_compileError, _linkError, _runtimeError) = (args[0], args[1], args[2]);
            return JsValue.Undefined;
        });
        Set("validate", args => _wasm.Validate(args[0].AsUint8Array()) is null);
        Set("compile", args =>
        {
            CheckCompilation();
            return Handle(_wasm.Compile(args[0].AsUint8Array()));
        });
        Set("compileAsync", args =>
        {
            JsValue resolve = args[1], reject = args[2];
            if (_host.CheckWasmCompilation() is { } refusal)
            {
                _engine.Call(reject, Error(_compileError, refusal));
                return JsValue.Undefined;
            }

            Task<IWasmModule>? task = null;
            var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "compiled", (_, _) =>
            {
                if (task!.IsCompletedSuccessfully)
                {
                    _engine.Call(resolve, Handle(task.Result));
                }
                else
                {
                    var error = task.Exception?.InnerException;
                    _engine.Call(reject, error switch
                    {
                        WasmCompileError compile => Error(_compileError, compile.Message),
                        OutOfMemoryException => Error(_rangeError, "Out of memory: the module could not be compiled."),
                        _ => Error(_compileError, error?.Message ?? "The module could not be compiled."),
                    });
                }

                // The reactions of the promise run now, inside this task.
                JintRealm.RunPromiseJobs(_engine);
                return JsValue.Undefined;
            }), [], null);
            task = _host.CompileWasm(args[0].AsUint8Array(), completion);
            return JsValue.Undefined;
        });
        Set("moduleExports", args => new JsArray(_engine, [.. Get<IWasmModule>(args[0]).Exports
            .Select(e => (JsValue)new JsArray(_engine, [e.Name, Kind(e.Kind)]))]));
        Set("moduleImports", args => new JsArray(_engine, [.. Get<IWasmModule>(args[0]).Imports
            .Select(i => (JsValue)new JsArray(_engine, [i.Module, i.Name, Kind(i.Kind)]))]));
        Set("customSections", args =>
        {
            var name = TypeConverter.ToString(args[1]);
            return new JsArray(_engine, [.. Get<IWasmModule>(args[0]).CustomSections.Where(s => s.Name == name)
                .Select(s => (JsValue)_engine.Intrinsics.ArrayBuffer.Construct(s.Contents.ToArray()))]);
        });
        Set("bind", args =>
        {
            _wrappers.AddOrUpdate((ObjectInstance)args[0], Get<object>(args[1]));
            return JsValue.Undefined;
        });
        Set("instantiate", args => Handle(Instantiate(Get<IWasmModule>(args[0]), args[1])));
        Set("instanceExports", args => new JsArray(_engine, [.. Get<IWasmInstance>(args[0]).Exports
            .Select(e => (JsValue)new JsArray(_engine, [e.Key, Kind(e.Value.ExternType.Kind), Export(e.Key, e.Value)]))]));

        Set("createMemory", args => Handle(_wasm.CreateMemory(new WasmMemoryType(
            new WasmLimits(UInt(args[0]), args[1].IsUndefined() ? null : UInt(args[1])), TypeConverter.ToBoolean(args[2])))));
        Set("memoryBuffer", args =>
        {
            var memory = Get<IWasmMemory>(args[0]);
            var bytes = memory.Bytes;
            if (memory.Type.Shared)
            {
                // JS API, "get buffer": the current SharedArrayBuffer while the memory has its length, a new one once it grew.
                var length = memory.Length;
                if (args[1] is ObjectInstance current && _sharedLengths.TryGetValue(current, out var made) && made.Value == length)
                {
                    return current;
                }

                var buffer = _createSharedBuffer(bytes, (uint)length, (uint)bytes.Length);
                _sharedLengths.AddOrUpdate(buffer, new StrongBox<long>(length));
                return buffer;
            }

            return args[1].IsArrayBuffer() && ReferenceEquals(args[1].AsArrayBuffer(), bytes)
                ? args[1]
                : _engine.Intrinsics.ArrayBuffer.Construct(bytes);
        });
        Set("memoryShared", args => Get<IWasmMemory>(args[0]).Type.Shared);
        Set("memoryGrow", args =>
        {
            var old = Get<IWasmMemory>(args[0]).Grow(UInt(args[1]));
            return old < 0 ? throw new JavaScriptException(Error(_rangeError, "WebAssembly.Memory.grow(): Maximum memory size exceeded")) : old;
        });

        Set("createTable", args =>
        {
            var element = RefType(TypeConverter.ToString(args[0]));
            var initial = TypeConverter.ToBoolean(args[4]) ? ToWasm(args[3], element) : DefaultOf(element);
            return Handle(_wasm.CreateTable(new WasmTableType(element, new WasmLimits(UInt(args[1]), args[2].IsUndefined() ? null : UInt(args[2]))),
                initial));
        });
        Set("tableLength", args => Get<IWasmTable>(args[0]).Size);
        Set("tableGet", args => ToJs(Get<IWasmTable>(args[0]).Get(UInt(args[1]))));
        Set("tableSet", args =>
        {
            var table = Get<IWasmTable>(args[0]);
            var type = table.Type.ElementType;
            table.Set(UInt(args[1]), TypeConverter.ToBoolean(args[3]) ? ToWasm(args[2], type) : DefaultOf(type));
            return JsValue.Undefined;
        });
        Set("tableGrow", args =>
        {
            var table = Get<IWasmTable>(args[0]);
            var type = table.Type.ElementType;
            var old = table.Grow(UInt(args[1]), TypeConverter.ToBoolean(args[3]) ? ToWasm(args[2], type) : DefaultOf(type));
            return old < 0 ? throw new JavaScriptException(Error(_rangeError, "WebAssembly.Table.grow(): failed to grow table")) : old;
        });

        Set("createGlobal", args =>
        {
            var type = ValueType(TypeConverter.ToString(args[0]));
            var value = TypeConverter.ToBoolean(args[3]) ? ToWasm(args[2], type) : DefaultOf(type);
            return Handle(_wasm.CreateGlobal(new WasmGlobalType(type, TypeConverter.ToBoolean(args[1])), value));
        });
        Set("globalGet", args => ToJs(Get<IWasmGlobal>(args[0]).Value));
        Set("globalSet", args =>
        {
            var global = Get<IWasmGlobal>(args[0]);
            if (!global.Type.Mutable)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "Can't set the value of an immutable global.");
            }

            global.Value = ToWasm(args[1], global.Type.ValueType);
            return JsValue.Undefined;
        });
        // Tags and exceptions (exception handling, #1255): a tag is the engine's, an exception a WasmTagException, so both are
        // the same objects WebAssembly code throws and catches.
        Set("createTag", args =>
        {
            var types = (ObjectInstance)args[0];
            var parameters = new WasmValueType[(int)TypeConverter.ToNumber(types.Get("length"))];
            for (var i = 0; i < parameters.Length; i++)
            {
                parameters[i] = ValueType(TypeConverter.ToString(types.Get(i.ToString(CultureInfo.InvariantCulture))));
            }

            return Handle(_wasm.CreateTag(new WasmTagType(new WasmFunctionType(parameters, []))));
        });
        Set("createException", args =>
        {
            var tag = Get<IWasmTag>(args[0]);
            var payload = (ObjectInstance)args[1];
            var parameters = tag.Type.Type.Parameters;
            if ((int)TypeConverter.ToNumber(payload.Get("length")) != parameters.Count)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError, $"The payload needs {parameters.Count} values.");
            }

            var values = new WasmValue[parameters.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = ToWasm(payload.Get(i.ToString(CultureInfo.InvariantCulture)), parameters[i]);
            }

            return Handle(new WasmTagException(tag, values));
        });
        Set("exceptionTag", args => Handle(Get<WasmTagException>(args[0]).Tag));
        Set("exceptionLength", args => Get<WasmTagException>(args[0]).Payload.Count);
        Set("exceptionArg", args => ToJs(Get<WasmTagException>(args[0]).Payload[(int)UInt(args[1])]));
        Set("coerce", args => ToJs(ToWasm(args[1], ValueType(TypeConverter.ToString(args[0])))));

        var install = engine.Evaluate(Prepared);
        var api = (ObjectInstance)engine.Call(install, native);
        _wrapModule = api.Get("Module");
        _wrapException = api.Get("Exception");
        _wrapMemory = api.Get("Memory");
    }

    /// <summary>
    /// For the structured clone: the compiled module behind a <c>WebAssembly.Module</c> or the shared memory behind a shared
    /// <c>WebAssembly.Memory</c> (#1312), shared, not copied; null for any value that is not a WebAssembly object. Throws a
    /// DataCloneError for the other WebAssembly objects (an unshared Memory, a Table, a Global, ...).
    /// </summary>
    public object? CloneOf(ObjectInstance value) => !_wrappers.TryGetValue(value, out var target) ? null : target switch
    {
        IWasmModule module => module,
        IWasmMemory { Type.Shared: true } memory => memory,
        _ => throw new Dom.DomException("DataCloneError", "This WebAssembly object could not be cloned."),
    };

    /// <summary>A <c>WebAssembly.Module</c> of this realm over a module compiled elsewhere (posted from another realm).</summary>
    public JsValue WrapModule(IWasmModule module) => _engine.Call(_wrapModule, Handle(module));

    /// <summary>A <c>WebAssembly.Memory</c> of this realm over a shared memory of another realm (posted to this one).</summary>
    public JsValue WrapMemory(IWasmMemory memory) => _engine.Call(_wrapMemory, Handle(memory));

    public void Dispose() => _timer.Dispose();

    private IWasmInstance Instantiate(IWasmModule module, JsValue resolved)
    {
        var values = (ObjectInstance)resolved;
        var index = 0;
        return Run(() => _wasm.Instantiate(module, import =>
        {
            var value = values.Get(index++.ToString(CultureInfo.InvariantCulture));
            return import.Type switch
            {
                WasmFunctionType type => value is ObjectInstance function && _exported.TryGetValue(function, out var exported)
                    ? exported
                    : _wasm.CreateFunction(type, HostCallback(value, type)),
                WasmGlobalType type when value.IsNumber() || value.IsBigInt() => ImportedNumber(import, type, value),
                _ => value is ObjectInstance handle && _objects.TryGetValue(handle, out var target) && target is IWasmExtern external
                    ? external
                    : throw new JavaScriptException(Error(_linkError, $"The import '{import.Module}.{import.Name}' has the wrong kind.")),
            };
        }, _interrupt));
    }

    // A number or BigInt for an imported global: a new immutable global of the import's type (JS API, "read the imports").
    private IWasmGlobal ImportedNumber(WasmImportDescriptor import, WasmGlobalType type, JsValue value)
    {
        var kind = type.ValueType.Kind;
        if (type.Mutable || kind == WasmValueKind.V128 || type.ValueType.IsReference || (kind == WasmValueKind.I64) != value.IsBigInt())
        {
            throw new JavaScriptException(Error(_linkError,
                $"The import '{import.Module}.{import.Name}' needs a WebAssembly.Global of type {type.ValueType}{(type.Mutable ? " (mutable)" : "")}."));
        }

        return _wasm.CreateGlobal(type, ToWasm(value, type.ValueType));
    }

    // A JavaScript function imported into a module. A WebAssembly.Exception it throws is caught by WebAssembly code by its tag;
    // any other JavaScript exception crosses as an exception of the JS tag, which catch_all catches (JS API).
    private WasmHostCallback HostCallback(JsValue function, WasmFunctionType type) => (arguments, results) =>
    {
        try
        {
            CallImport(function, type, arguments, results);
        }
        catch (JavaScriptException e)
        {
            throw ExceptionOf(e.Error) ?? new WasmTagException(_jsTag, ToWasm(e.Error, WasmValueType.ExternRef));
        }
    };

    // Calls an imported JavaScript function: its arguments as JS values, its result as the function type's results.
    private void CallImport(JsValue function, WasmFunctionType type, ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results)
    {
        var jsArguments = new JsValue[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            jsArguments[i] = ToJs(arguments[i]);
        }

        JsValue result;
        // The script runs under the script's time limit, not under the WebAssembly call's.
        var inWasm = _timeLimit.LeaveWasm();
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timeLimit.Nested++;

        try
        {
            result = _engine.Call(function, JsValue.Undefined, jsArguments);
        }
        finally
        {
            _timeLimit.Nested--;
            _timeLimit.Restore(inWasm);
            if (_wasmDepth > 0)
            {
                ArmTimer();
            }
        }

        if (results.Length == 1)
        {
            results[0] = ToWasm(result, type.Results[0]);
        }
        else if (results.Length > 1)
        {
            var items = _engine.Call(_engine.Intrinsics.Array.Get("from"), _engine.Intrinsics.Array, [result]) as ObjectInstance;
            var length = items is null ? 0 : (int)TypeConverter.ToLength(items.Get("length"));
            if (length != results.Length)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError, $"The function must return {results.Length} values.");
            }

            for (var i = 0; i < results.Length; i++)
            {
                results[i] = ToWasm(items!.Get(i.ToString(CultureInfo.InvariantCulture)), type.Results[i]);
            }
        }
    }

    private JsValue Export(string name, IWasmExtern value) => value is IWasmFunction function ? FunctionOf(function, name) : Handle(value);

    // The exported function of a wasm function (JS API, "a new Exported Function"): length is the parameter count; name is the
    // export's name (the contract does not tell the function index the JS API names it by), empty for a function from a table.
    private JsValue FunctionOf(IWasmFunction function, string name = "")
    {
        if (_functions.TryGetValue(function, out var existing))
        {
            return existing;
        }

        var type = function.Type;
        var created = new ClrFunction(_engine, name, (_, args) => Call(callArgs =>
        {
            var arguments = new WasmValue[type.Parameters.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = ToWasm(i < callArgs.Length ? callArgs[i] : JsValue.Undefined, type.Parameters[i]);
            }

            var results = Run(() => function.Invoke(arguments));
            return results.Length switch
            {
                0 => JsValue.Undefined,
                1 => ToJs(results[0]),
                _ => new JsArray(_engine, [.. results.Select(ToJs)]),
            };
        }, args), type.Parameters.Count);
        _functions.AddOrUpdate(function, created);
        _exported.AddOrUpdate(created, function);
        return created;
    }

    /// <summary>
    /// Runs WebAssembly code under its own time limit (#1258): each outermost call may run WebAssembly code for
    /// ScriptLimits.WasmCallTimeout (the time of scripts it calls does not count; they run under the script's limit), and that time does not count
    /// to the script around the call. The timer requests the interrupt; an interrupted call ends the script with its own console
    /// error.
    /// </summary>
    private T Run<T>(Func<T> call)
    {
        var inWasm = _timeLimit.EnterWasm();
        if (_wasmDepth++ == 0)
        {
            _interrupt.Reset();
            _callWasmMark = _timeLimit.WasmMark();
        }

        // WebAssembly starts running: the outermost call, or a call from a script that WebAssembly called (an import calling
        // back into an export), whose timer stood still while the script ran. Both count to the outermost call's limit.
        if (!inWasm)
        {
            ArmTimer();
        }

        try
        {
            return call();
        }
        catch (WasmInterruptedError)
        {
            throw new WasmTimeoutException();
        }
        finally
        {
            if (--_wasmDepth == 0)
            {
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _interrupt.Reset();
            }
            else if (!inWasm)
            {
                // Back in the script that WebAssembly called: its time is the script's.
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }

            _timeLimit.Restore(inWasm);
        }
    }

    /// <summary>Arms the interrupt with what is left of the outermost call's WebAssembly time.</summary>
    private void ArmTimer()
    {
        if (_callTimeout is { } callTimeout)
        {
            var left = callTimeout - _timeLimit.WasmTimeSince(_callWasmMark);
            _timer.Change(left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    // ToWebAssemblyValue (JS API).
    private WasmValue ToWasm(JsValue value, WasmValueType type)
    {
        switch (type.Kind)
        {
            case WasmValueKind.I32:
                return WasmValue.I32(TypeConverter.ToInt32(value));
            case WasmValueKind.I64:
                return WasmValue.I64((long)(ulong)(TypeConverter.ToBigInt(value) & ulong.MaxValue));
            case WasmValueKind.F32:
                return WasmValue.F32((float)TypeConverter.ToNumber(value));
            case WasmValueKind.F64:
                return WasmValue.F64(TypeConverter.ToNumber(value));
            case WasmValueKind.V128:
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "A v128 value cannot pass between JavaScript and WebAssembly.");
        }

        if (value.IsNull())
        {
            return type.Nullable
                ? WasmValue.Reference(type, null)
                : throw new JavaScriptException(_engine.Intrinsics.TypeError, $"null is not a value of the type {type}.");
        }

        switch (type.Heap.Kind)
        {
            case WasmHeapKind.Extern:
                return WasmValue.Reference(type, value);
            case WasmHeapKind.Exn or WasmHeapKind.NoExn:
                // exnref cannot cross from JavaScript (JS API, ToWebAssemblyValue).
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "An exnref value cannot pass between JavaScript and WebAssembly.");
            case WasmHeapKind.Func or WasmHeapKind.Concrete when value is ObjectInstance function && _exported.TryGetValue(function, out var exported):
                return WasmValue.Reference(type, exported);
            case WasmHeapKind.Func or WasmHeapKind.NoFunc or WasmHeapKind.NoExtern or WasmHeapKind.None:
                throw new JavaScriptException(_engine.Intrinsics.TypeError, $"The value is not a value of the type {type} (an exported WebAssembly function or null).");
            default:
                // GC references are opaque: only a reference that came from WebAssembly can go back.
                return value is ObjectInstance wrapper && _opaqueTargets.TryGetValue(wrapper, out var target)
                    ? WasmValue.Reference(type, target)
                    : throw new JavaScriptException(_engine.Intrinsics.TypeError, $"The value is not a value of the type {type}.");
        }
    }

    // ToJSValue (JS API).
    private JsValue ToJs(WasmValue value)
    {
        switch (value.Type.Kind)
        {
            case WasmValueKind.I32:
                return value.AsI32();
            case WasmValueKind.I64:
                return new JsBigInt(new BigInteger(value.AsI64()));
            case WasmValueKind.F32:
                return (double)value.AsF32();
            case WasmValueKind.F64:
                return value.AsF64();
            case WasmValueKind.V128:
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "A v128 value cannot pass between WebAssembly and JavaScript.");
        }

        return value.AsReference() switch
        {
            null => JsValue.Null,
            JsValue js => js,
            IWasmFunction function => FunctionOf(function),
            // exnref cannot cross to JavaScript (JS API, ToJSValue); an exception reaches JavaScript only by being thrown.
            WasmTagException => throw new JavaScriptException(_engine.Intrinsics.TypeError, "An exnref value cannot pass between WebAssembly and JavaScript."),
            var reference => Opaque(reference),
        };
    }

    private ObjectInstance Opaque(object reference)
    {
        if (_opaque.TryGetValue(reference, out var existing))
        {
            return existing;
        }

        var wrapper = new JsObject(_engine);
        wrapper.PreventExtensions();
        _opaque.AddOrUpdate(reference, wrapper);
        _opaqueTargets.AddOrUpdate(wrapper, reference);
        return wrapper;
    }

    // The default value of a table element or a global without an initial value: zero, or undefined for externref (JS API).
    private WasmValue DefaultOf(WasmValueType type) =>
        type.IsReference && type.Heap.Kind == WasmHeapKind.Extern ? ToWasm(JsValue.Undefined, type) : WasmValue.Default(type);

    private void CheckCompilation()
    {
        if (_host.CheckWasmCompilation() is { } refusal)
        {
            throw new JavaScriptException(Error(_compileError, refusal));
        }
    }

    private JsValue Call(Func<JsValue[], JsValue> body, JsValue[] args)
    {
        try
        {
            return body(args);
        }
        catch (WasmTagException e) when (e.Tag == _jsTag)
        {
            // A JavaScript exception that crossed WebAssembly uncaught (or was rethrown there): its own value again.
            throw new JavaScriptException(ToJs(e.Payload[0]));
        }
        catch (WasmTagException e)
        {
            // An uncaught WebAssembly exception reaches JavaScript as its WebAssembly.Exception (the same object each time).
            throw new JavaScriptException(_engine.Call(_wrapException, Handle(e)));
        }
        catch (WasmCompileError e)
        {
            throw new JavaScriptException(Error(_compileError, e.Message));
        }
        catch (WasmLinkError e)
        {
            throw new JavaScriptException(Error(_linkError, e.Message));
        }
        catch (WasmRuntimeError e)
        {
            // A trap, also call stack exhaustion: a RuntimeError with the JavaScript stack of the call.
            throw new JavaScriptException(Error(_runtimeError, e.Message));
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OutOfMemoryException)
        {
            throw new JavaScriptException(Error(_rangeError, e.Message));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidCastException or NotSupportedException)
        {
            throw new JavaScriptException(_engine.Intrinsics.TypeError, e.Message);
        }
    }

    // The WasmTagException behind a WebAssembly.Exception of this realm; null for any other value.
    private WasmTagException? ExceptionOf(JsValue value) =>
        value is ObjectInstance wrapper && _wrappers.TryGetValue(wrapper, out var target) ? target as WasmTagException : null;

    private JsValue Error(JsValue constructor, string message) => _engine.Construct(constructor, message);

    private JsValue Handle(object value)
    {
        if (_handles.TryGetValue(value, out var existing))
        {
            return existing;
        }

        if (value is IWasmMemory { Type.Shared: true } shared)
        {
            // A shared memory that reaches JavaScript waits and notifies in Jint's waiters of its bytes from now on.
            shared.WaiterList ??= JintSharedBuffers.WaiterList(shared.Bytes);
        }

        var handle = new JsObject(_engine);
        _objects.AddOrUpdate(handle, value);
        _handles.AddOrUpdate(value, handle);
        return handle;
    }

    private T Get<T>(JsValue handle) where T : class =>
        handle is ObjectInstance instance && _objects.TryGetValue(instance, out var value) && value is T typed
            ? typed
            : throw new ArgumentException($"The argument is not a {typeof(T).Name.Replace("IWasm", "", StringComparison.Ordinal)}.");

    private static string Kind(WasmExternKind kind) => kind switch
    {
        WasmExternKind.Function => "function",
        WasmExternKind.Table => "table",
        WasmExternKind.Memory => "memory",
        WasmExternKind.Global => "global",
        _ => "tag",
    };

    private static WasmValueType ValueType(string name) => name switch
    {
        "i32" => WasmValueType.I32,
        "i64" => WasmValueType.I64,
        "f32" => WasmValueType.F32,
        "f64" => WasmValueType.F64,
        "v128" => WasmValueType.V128,
        _ => RefType(name),
    };

    private static WasmValueType RefType(string name) => name switch
    {
        "externref" => WasmValueType.ExternRef,
        "exnref" => WasmValueType.ExnRef,
        _ => WasmValueType.FuncRef,
    };

    private static uint UInt(JsValue value) => (uint)TypeConverter.ToNumber(value);
}

/// <summary>A WebAssembly call that ran longer than its time limit (its own console error, #1258).</summary>
internal sealed class WasmTimeoutException() : TimeoutException("The WebAssembly code ran longer than the time limit.");
