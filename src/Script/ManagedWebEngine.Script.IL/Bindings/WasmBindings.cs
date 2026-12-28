using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The JavaScript API of WebAssembly in a realm with a document (#1253, #1496): the JavaScript of <see cref="WasmScript"/>,
/// the same Jint runs, over the host's <see cref="IWasmEngine"/>. This class compiles, instantiates and converts values (JS
/// API, ToWebAssemblyValue and ToJSValue); contract objects cross as opaque handle objects. Exported functions are functions of
/// their own, one per wasm function, and a memory's buffer is an ArrayBuffer over the memory's own bytes
/// (<see cref="IWasmMemory.Bytes"/>); a shared memory's is a SharedArrayBuffer over them (#1312) whose Atomics share their
/// waiters with the memory's wait and notify instructions (<see cref="IWasmMemory.WaiterList"/>). Each outermost call runs
/// WebAssembly code under its own time limit (#1258, <see cref="ScriptLimits.WasmCallTimeout"/>), which a timer enforces
/// through the realm's one interrupt; that time does not count to the script around the call. Engine thread only.
/// </summary>
internal sealed class WasmBindings : IDisposable
{
    private const string TimeoutMessage = "The WebAssembly code ran longer than the time limit and was stopped.";

    private readonly Realm _realm;
    private readonly IScriptHost _host;
    private readonly IWasmEngine _wasm;
    private readonly TimeSpan? _callTimeout;

    // Contract objects behind opaque handle objects of the script, and the one handle of each object.
    private readonly ConditionalWeakTable<JsObject, object> _objects = new();
    private readonly ConditionalWeakTable<object, JsObject> _handles = new();

    // Exported functions: one function per wasm function, and back (an exported function imported into a module).
    private readonly ConditionalWeakTable<IWasmFunction, JsFunction> _functions = new();
    private readonly ConditionalWeakTable<JsObject, IWasmFunction> _exported = new();

    // Opaque wrappers of GC references (any, eq, struct, array, ...), which JavaScript can only pass back.
    private readonly ConditionalWeakTable<object, JsObject> _opaque = new();
    private readonly ConditionalWeakTable<JsObject, object> _opaqueTargets = new();

    // The script's WebAssembly objects and the contract object each wraps, for thrown exceptions and the structured clone.
    private readonly ConditionalWeakTable<JsObject, object> _wrappers = new();

    // The length each SharedArrayBuffer of a shared memory was made for; the memory's first block (its lock and waiters, which
    // every SharedArrayBuffer over it shares, in every realm) is the process-wide one of Realm.SharedBlockOf.
    private readonly ConditionalWeakTable<JsArrayBuffer, StrongBox<long>> _sharedLengths = new();

    // The realm's interrupt, requested by the timer when a wasm call runs past its time limit; the WebAssembly time of the
    // outermost running call so far and the start of the running stretch of WebAssembly code.
    private readonly WasmInterrupt _interrupt = new();
    private readonly Timer _timer;
    private int _wasmDepth;
    private long _wasmTicks;
    private long _stretchStart;

    // The JS API's own tag (JSTag): a JavaScript exception other than a WebAssembly.Exception crosses into WebAssembly as an
    // exception of this tag with the thrown value as its externref payload, so catch_all catches it (#1311).
    private readonly IWasmTag _jsTag;

    private readonly object _wrapException;
    private readonly object _wrapModule;
    private readonly object _wrapMemory;
    private object _compileError = Undefined.Value;
    private object _linkError = Undefined.Value;
    private object _runtimeError = Undefined.Value;

    public WasmBindings(Realm realm, IWasmEngine wasm, TimeSpan? callTimeout)
    {
        _realm = realm;
        _host = realm.Host;
        _wasm = wasm;
        _callTimeout = callTimeout;
        _jsTag = wasm.CreateTag(new WasmTagType(new WasmFunctionType([WasmValueType.ExternRef], [])));
        _timer = new Timer(_ => _interrupt.Request());

        var native = new JsObject(realm.ObjectPrototype);
        void Set(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => Call(body, args)), PropertyFlags.All));
        object Arg(object[] args, int index) => WebIdl.Arg(args, index);

        Set("errors", args =>
        {
            (_compileError, _linkError, _runtimeError) = (Arg(args, 0), Arg(args, 1), Arg(args, 2));
            return Undefined.Value;
        });
        Set("validate", args => _wasm.Validate(Bytes(Arg(args, 0))) is null);
        Set("compile", args =>
        {
            if (_host.CheckWasmCompilation() is { } refusal)
            {
                throw new JsThrow(Error(_compileError, refusal));
            }

            return Handle(_wasm.Compile(Bytes(Arg(args, 0))));
        });
        Set("compileAsync", args =>
        {
            object resolve = Arg(args, 1), reject = Arg(args, 2);
            if (_host.CheckWasmCompilation() is { } refusal)
            {
                Operations.Call(reject, Undefined.Value, [Error(_compileError, refusal)], "reject");
                return Undefined.Value;
            }

            Task<IWasmModule>? task = null;
            var completion = realm.CallbackOf(new NativeFunction(realm, "compiled", 0, (_, _) =>
            {
                if (task!.IsCompletedSuccessfully)
                {
                    Operations.Call(resolve, Undefined.Value, [Handle(task.Result)], "resolve");
                }
                else
                {
                    var error = task.Exception?.InnerException;
                    Operations.Call(reject, Undefined.Value, [error switch
                    {
                        WasmCompileError compile => Error(_compileError, compile.Message),
                        OutOfMemoryException => Error(Operations.Get(realm.GlobalObject, "RangeError"), "Out of memory: the module could not be compiled."),
                        _ => Error(_compileError, error?.Message ?? "The module could not be compiled."),
                    }], "reject");
                }

                return Undefined.Value;
            }));
            task = _host.CompileWasm(Bytes(Arg(args, 0)), completion);
            return Undefined.Value;
        });
        Set("moduleExports", args => Runtime.CreateArray([.. Get<IWasmModule>(Arg(args, 0)).Exports
            .Select(e => Runtime.CreateArray([e.Name, Kind(e.Kind)]))]));
        Set("moduleImports", args => Runtime.CreateArray([.. Get<IWasmModule>(Arg(args, 0)).Imports
            .Select(i => Runtime.CreateArray([i.Module, i.Name, Kind(i.Kind)]))]));
        Set("customSections", args =>
        {
            var name = Operations.ToString(Arg(args, 1));
            return Runtime.CreateArray([.. Get<IWasmModule>(Arg(args, 0)).CustomSections.Where(s => s.Name == name)
                .Select(s => (object)Buffer(s.Contents.ToArray()))]);
        });
        Set("bind", args =>
        {
            _wrappers.AddOrUpdate((JsObject)Arg(args, 0), Get<object>(Arg(args, 1)));
            return Undefined.Value;
        });
        Set("instantiate", args => Handle(Instantiate(Get<IWasmModule>(Arg(args, 0)), Arg(args, 1))));
        Set("instanceExports", args => Runtime.CreateArray([.. Get<IWasmInstance>(Arg(args, 0)).Exports
            .Select(e => Runtime.CreateArray([e.Key, Kind(e.Value.ExternType.Kind), Export(e.Key, e.Value)]))]));

        Set("createMemory", args => Handle(_wasm.CreateMemory(new WasmMemoryType(
            new WasmLimits(UInt(Arg(args, 0)), Arg(args, 1) is Undefined ? null : UInt(Arg(args, 1))), Operations.ToBoolean(Arg(args, 2))))));
        Set("memoryBuffer", args =>
        {
            var memory = Get<IWasmMemory>(Arg(args, 0));
            var bytes = memory.Bytes;
            if (memory.Type.Shared)
            {
                // JS API, "get buffer": the current SharedArrayBuffer while the memory has its length, a new one once it grew.
                var length = memory.Length;
                if (Arg(args, 1) is JsArrayBuffer current && _sharedLengths.TryGetValue(current, out var made) && made.Value == length)
                {
                    return current;
                }

                var first = SharedBlockOf(memory);
                var buffer = new JsArrayBuffer(realm.SharedArrayBufferPrototype,
                    first.ByteLength == length ? first : new SharedBlock(first, (int)length));
                _sharedLengths.AddOrUpdate(buffer, new StrongBox<long>(length));
                return buffer;
            }

            return Arg(args, 1) is JsArrayBuffer { Detached: false } existing && ReferenceEquals(existing.Data, bytes)
                ? existing
                : Over(bytes);
        });
        Set("memoryShared", args => Get<IWasmMemory>(Arg(args, 0)).Type.Shared);
        Set("memoryGrow", args =>
        {
            var old = Get<IWasmMemory>(Arg(args, 0)).Grow(UInt(Arg(args, 1)));
            return old < 0 ? throw Operations.RangeError("WebAssembly.Memory.grow(): Maximum memory size exceeded") : (double)old;
        });

        Set("createTable", args =>
        {
            var element = RefType(Operations.ToString(Arg(args, 0)));
            var initial = Operations.ToBoolean(Arg(args, 4)) ? ToWasm(Arg(args, 3), element) : DefaultOf(element);
            return Handle(_wasm.CreateTable(new WasmTableType(element,
                new WasmLimits(UInt(Arg(args, 1)), Arg(args, 2) is Undefined ? null : UInt(Arg(args, 2)))), initial));
        });
        Set("tableLength", args => (double)Get<IWasmTable>(Arg(args, 0)).Size);
        Set("tableGet", args => ToJs(Get<IWasmTable>(Arg(args, 0)).Get(UInt(Arg(args, 1)))));
        Set("tableSet", args =>
        {
            var table = Get<IWasmTable>(Arg(args, 0));
            var type = table.Type.ElementType;
            table.Set(UInt(Arg(args, 1)), Operations.ToBoolean(Arg(args, 3)) ? ToWasm(Arg(args, 2), type) : DefaultOf(type));
            return Undefined.Value;
        });
        Set("tableGrow", args =>
        {
            var table = Get<IWasmTable>(Arg(args, 0));
            var type = table.Type.ElementType;
            var old = table.Grow(UInt(Arg(args, 1)), Operations.ToBoolean(Arg(args, 3)) ? ToWasm(Arg(args, 2), type) : DefaultOf(type));
            return old < 0 ? throw Operations.RangeError("WebAssembly.Table.grow(): failed to grow table") : (double)old;
        });

        Set("createGlobal", args =>
        {
            var type = ValueType(Operations.ToString(Arg(args, 0)));
            var value = Operations.ToBoolean(Arg(args, 3)) ? ToWasm(Arg(args, 2), type) : DefaultOf(type);
            return Handle(_wasm.CreateGlobal(new WasmGlobalType(type, Operations.ToBoolean(Arg(args, 1))), value));
        });
        Set("globalGet", args => ToJs(Get<IWasmGlobal>(Arg(args, 0)).Value));
        Set("globalSet", args =>
        {
            var global = Get<IWasmGlobal>(Arg(args, 0));
            if (!global.Type.Mutable)
            {
                throw Operations.TypeError("Can't set the value of an immutable global.");
            }

            global.Value = ToWasm(Arg(args, 1), global.Type.ValueType);
            return Undefined.Value;
        });
        // Tags and exceptions (exception handling, #1255): a tag is the engine's, an exception a WasmTagException, so both are
        // the same objects WebAssembly code throws and catches.
        Set("createTag", args =>
        {
            var types = Iteration.ToList(Arg(args, 0));
            return Handle(_wasm.CreateTag(new WasmTagType(new WasmFunctionType(
                [.. types.Select(type => ValueType(Operations.ToString(type)))], []))));
        });
        Set("createException", args =>
        {
            var tag = Get<IWasmTag>(Arg(args, 0));
            var payload = Iteration.ToList(Arg(args, 1));
            var parameters = tag.Type.Type.Parameters;
            if (payload.Count != parameters.Count)
            {
                throw Operations.TypeError($"The payload needs {parameters.Count} values.");
            }

            var values = new WasmValue[parameters.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = ToWasm(payload[i], parameters[i]);
            }

            return Handle(new WasmTagException(tag, values));
        });
        Set("exceptionTag", args => Handle(Get<WasmTagException>(Arg(args, 0)).Tag));
        Set("exceptionLength", args => (double)Get<WasmTagException>(Arg(args, 0)).Payload.Count);
        Set("exceptionArg", args => ToJs(Get<WasmTagException>(Arg(args, 0)).Payload[(int)UInt(Arg(args, 1))]));
        Set("coerce", args => ToJs(ToWasm(Arg(args, 1), ValueType(Operations.ToString(Arg(args, 0))))));

        var api = (JsObject)realm.RunBindingScript(WasmScript.Source, WasmScript.SourceUrl, [native]);
        _wrapException = Operations.Get(api, "Exception");
        _wrapModule = Operations.Get(api, "Module");
        _wrapMemory = Operations.Get(api, "Memory");
    }

    /// <summary>
    /// For the structured clone (#1572, as Jint's): the compiled module behind a <c>WebAssembly.Module</c> or the shared memory
    /// behind a shared <c>WebAssembly.Memory</c>, shared, not copied; null for any value that is not a WebAssembly object. A
    /// DataCloneError for the other WebAssembly objects (an unshared Memory, a Table, a Global, ...).
    /// </summary>
    public object? CloneOf(JsObject value) => !_wrappers.TryGetValue(value, out var target) ? null : target switch
    {
        IWasmModule module => module,
        IWasmMemory { Type.Shared: true } memory => memory,
        _ => throw new Dom.DomException("DataCloneError", "This WebAssembly object could not be cloned."),
    };

    /// <summary>A <c>WebAssembly.Module</c> of this realm over a module compiled elsewhere (posted from another realm).</summary>
    public object WrapModule(IWasmModule module) => Operations.Call(_wrapModule, Undefined.Value, [Handle(module)], "WebAssembly.Module");

    /// <summary>A <c>WebAssembly.Memory</c> of this realm over a shared memory of another realm (posted to this one).</summary>
    public object WrapMemory(IWasmMemory memory) => Operations.Call(_wrapMemory, Undefined.Value, [Handle(memory)], "WebAssembly.Memory");

    public void Dispose() => _timer.Dispose();

    private IWasmInstance Instantiate(IWasmModule module, object resolved)
    {
        var values = Iteration.ToList(resolved);
        var index = 0;
        return Run(() => _wasm.Instantiate(module, import =>
        {
            var value = index < values.Count ? values[index] : Undefined.Value;
            index++;
            return import.Type switch
            {
                WasmFunctionType type => value is JsObject function && _exported.TryGetValue(function, out var exported)
                    ? exported
                    : _wasm.CreateFunction(type, HostCallback(value, type)),
                WasmGlobalType type when value is double or BigInteger => ImportedNumber(import, type, value),
                _ => value is JsObject handle && _objects.TryGetValue(handle, out var target) && target is IWasmExtern external
                    ? external
                    : throw new JsThrow(Error(_linkError, $"The import '{import.Module}.{import.Name}' has the wrong kind.")),
            };
        }, _interrupt));
    }

    // A number or BigInt for an imported global: a new immutable global of the import's type (JS API, "read the imports").
    private IWasmGlobal ImportedNumber(WasmImportDescriptor import, WasmGlobalType type, object value)
    {
        var kind = type.ValueType.Kind;
        if (type.Mutable || kind == WasmValueKind.V128 || type.ValueType.IsReference || (kind == WasmValueKind.I64) != value is BigInteger)
        {
            throw new JsThrow(Error(_linkError,
                $"The import '{import.Module}.{import.Name}' needs a WebAssembly.Global of type {type.ValueType}{(type.Mutable ? " (mutable)" : "")}."));
        }

        return _wasm.CreateGlobal(type, ToWasm(value, type.ValueType));
    }

    // A JavaScript function imported into a module. A WebAssembly.Exception it throws is caught by WebAssembly code by its tag;
    // any other JavaScript exception crosses as an exception of the JS tag, which catch_all catches (JS API).
    private WasmHostCallback HostCallback(object function, WasmFunctionType type) => (arguments, results) =>
    {
        try
        {
            CallImport(function, type, arguments, results);
        }
        catch (JsThrow e)
        {
            throw ExceptionOf(e.Value) ?? new WasmTagException(_jsTag, [ToWasm(e.Value, WasmValueType.ExternRef)]);
        }
    };

    // Calls an imported JavaScript function: its arguments as JS values, its result as the function type's results. The
    // script runs under the script's time limit, not under the WebAssembly call's.
    private void CallImport(object function, WasmFunctionType type, ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results)
    {
        var jsArguments = new object[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            jsArguments[i] = ToJs(arguments[i]);
        }

        object result;
        EndStretch();
        try
        {
            result = Operations.Call(function, Undefined.Value, jsArguments, "The imported function");
        }
        finally
        {
            StartStretch();
        }

        if (results.Length == 1)
        {
            results[0] = ToWasm(result, type.Results[0]);
        }
        else if (results.Length > 1)
        {
            var items = Iteration.ToList(result);
            if (items.Count != results.Length)
            {
                throw Operations.TypeError($"The function must return {results.Length} values.");
            }

            for (var i = 0; i < results.Length; i++)
            {
                results[i] = ToWasm(items[i], type.Results[i]);
            }
        }
    }

    private object Export(string name, IWasmExtern value) => value is IWasmFunction function ? FunctionOf(function, name) : Handle(value);

    // The exported function of a wasm function (JS API, "a new Exported Function"): length is the parameter count; name is the
    // export's name (the contract does not tell the function index the JS API names it by), empty for a function from a table.
    private JsFunction FunctionOf(IWasmFunction function, string name = "")
    {
        if (_functions.TryGetValue(function, out var existing))
        {
            return existing;
        }

        var type = function.Type;
        var created = new NativeFunction(_realm, name, type.Parameters.Count, (_, args) => Call(callArgs =>
        {
            var arguments = new WasmValue[type.Parameters.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = ToWasm(WebIdl.Arg(callArgs, i), type.Parameters[i]);
            }

            var results = Run(() => function.Invoke(arguments));
            return results.Length switch
            {
                0 => Undefined.Value,
                1 => ToJs(results[0]),
                _ => Runtime.CreateArray([.. results.Select(ToJs)]),
            };
        }, args));
        _functions.AddOrUpdate(function, created);
        _exported.AddOrUpdate(created, function);
        return created;
    }

    /// <summary>
    /// Runs WebAssembly code under its own time limit (#1258): each outermost call may run WebAssembly code for
    /// ScriptLimits.WasmCallTimeout (the time of scripts it calls does not count; they run under the script's limit), and that
    /// time does not count to the script around the call. The timer requests the interrupt; an interrupted call ends the script
    /// with its own error.
    /// </summary>
    private T Run<T>(Func<T> call)
    {
        if (_wasmDepth++ == 0)
        {
            _interrupt.Reset();
            _wasmTicks = 0;
        }

        StartStretch();
        try
        {
            return call();
        }
        catch (WasmInterruptedError)
        {
            throw new ScriptLimitException(TimeoutMessage);
        }
        finally
        {
            EndStretch();
            if (--_wasmDepth == 0)
            {
                _interrupt.Reset();
            }
        }
    }

    // WebAssembly code starts running: the timer gets what is left of the outermost call's WebAssembly time.
    private void StartStretch()
    {
        _stretchStart = Stopwatch.GetTimestamp();
        if (_callTimeout is { } callTimeout)
        {
            var left = callTimeout - Stopwatch.GetElapsedTime(0, _wasmTicks);
            _timer.Change(left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    // WebAssembly code stops running (it returned or calls a script): its time counts to the call, not to the script.
    private void EndStretch()
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var ran = Stopwatch.GetTimestamp() - _stretchStart;
        _wasmTicks += ran;
        _realm.ExcludeFromTimeLimit(ran);
    }

    // ToWebAssemblyValue (JS API).
    private WasmValue ToWasm(object value, WasmValueType type)
    {
        switch (type.Kind)
        {
            case WasmValueKind.I32:
                return WasmValue.I32(Operations.ToInt32(value));
            case WasmValueKind.I64:
                return WasmValue.I64((long)(ulong)(Operations.ToBigInt(value) & ulong.MaxValue));
            case WasmValueKind.F32:
                return WasmValue.F32((float)Operations.ToNumber(value));
            case WasmValueKind.F64:
                return WasmValue.F64(Operations.ToNumber(value));
            case WasmValueKind.V128:
                throw Operations.TypeError("A v128 value cannot pass between JavaScript and WebAssembly.");
        }

        if (value is null)
        {
            return type.Nullable
                ? WasmValue.Reference(type, null)
                : throw Operations.TypeError($"null is not a value of the type {type}.");
        }

        switch (type.Heap.Kind)
        {
            case WasmHeapKind.Extern:
                return WasmValue.Reference(type, value);
            case WasmHeapKind.Exn:
                // exnref cannot cross from JavaScript (JS API, ToWebAssemblyValue).
                throw Operations.TypeError("An exnref value cannot pass between JavaScript and WebAssembly.");
            case WasmHeapKind.Func or WasmHeapKind.Concrete when value is JsObject function && _exported.TryGetValue(function, out var exported):
                return WasmValue.Reference(type, exported);
            case WasmHeapKind.Func or WasmHeapKind.NoFunc or WasmHeapKind.NoExtern or WasmHeapKind.None:
                throw Operations.TypeError($"The value is not a value of the type {type} (an exported WebAssembly function or null).");
            default:
                // GC references are opaque: only a reference that came from WebAssembly can go back.
                return value is JsObject wrapper && _opaqueTargets.TryGetValue(wrapper, out var target)
                    ? WasmValue.Reference(type, target)
                    : throw Operations.TypeError($"The value is not a value of the type {type}.");
        }
    }

    // ToJSValue (JS API).
    private object ToJs(WasmValue value)
    {
        switch (value.Type.Kind)
        {
            case WasmValueKind.I32:
                return (double)value.AsI32();
            case WasmValueKind.I64:
                return new BigInteger(value.AsI64());
            case WasmValueKind.F32:
                return (double)value.AsF32();
            case WasmValueKind.F64:
                return value.AsF64();
            case WasmValueKind.V128:
                throw Operations.TypeError("A v128 value cannot pass between WebAssembly and JavaScript.");
        }

        return value.AsReference() switch
        {
            null => null!,
            IWasmFunction function => FunctionOf(function),
            // exnref cannot cross to JavaScript (JS API, ToJSValue); an exception reaches JavaScript only by being thrown.
            WasmTagException => throw Operations.TypeError("An exnref value cannot pass between WebAssembly and JavaScript."),
            // A value of JavaScript (an externref), as it went in.
            JsObject or string or double or bool or BigInteger or Undefined or JsSymbol => value.AsReference()!,
            var reference => Opaque(reference),
        };
    }

    private JsObject Opaque(object reference)
    {
        if (_opaque.TryGetValue(reference, out var existing))
        {
            return existing;
        }

        var wrapper = new JsObject(_realm.ObjectPrototype) { Extensible = false };
        _opaque.AddOrUpdate(reference, wrapper);
        _opaqueTargets.AddOrUpdate(wrapper, reference);
        return wrapper;
    }

    // The default value of a table element or a global without an initial value: zero, or undefined for externref (JS API).
    private WasmValue DefaultOf(WasmValueType type) =>
        type.IsReference && type.Heap.Kind == WasmHeapKind.Extern ? ToWasm(Undefined.Value, type) : WasmValue.Default(type);

    private object Call(Func<object[], object> body, object[] args)
    {
        try
        {
            return body(args);
        }
        catch (WasmTagException e) when (e.Tag == _jsTag)
        {
            // A JavaScript exception that crossed WebAssembly uncaught (or was rethrown there): its own value again.
            throw new JsThrow(ToJs(e.Payload[0]));
        }
        catch (WasmTagException e)
        {
            // An uncaught WebAssembly exception reaches JavaScript as its WebAssembly.Exception (the same object each time).
            throw new JsThrow(Operations.Call(_wrapException, Undefined.Value, [Handle(e)], "WebAssembly.Exception"));
        }
        catch (WasmCompileError e)
        {
            throw new JsThrow(Error(_compileError, e.Message));
        }
        catch (WasmLinkError e)
        {
            throw new JsThrow(Error(_linkError, e.Message));
        }
        catch (WasmRuntimeError e)
        {
            // A trap, also call stack exhaustion: a RuntimeError.
            throw new JsThrow(Error(_runtimeError, e.Message));
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OutOfMemoryException)
        {
            throw Operations.RangeError(e.Message);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidCastException or NotSupportedException)
        {
            throw Operations.TypeError(e.Message);
        }
    }

    // The WasmTagException behind a WebAssembly.Exception of this realm; null for any other value.
    private WasmTagException? ExceptionOf(object value) =>
        value is JsObject wrapper && _wrappers.TryGetValue(wrapper, out var target) ? target as WasmTagException : null;

    private static object Error(object constructor, string message) => Operations.Construct(constructor, [message], "WebAssembly error");

    private JsObject Handle(object value)
    {
        if (_handles.TryGetValue(value, out var existing))
        {
            return existing;
        }

        if (value is IWasmMemory { Type.Shared: true } shared)
        {
            // A shared memory that reaches JavaScript waits and notifies in the waiters of its SharedArrayBuffers from now on.
            shared.WaiterList ??= new BlockWaiters(SharedBlockOf(shared));
        }

        var handle = new JsObject(_realm.ObjectPrototype);
        _objects.AddOrUpdate(handle, value);
        _handles.AddOrUpdate(value, handle);
        return handle;
    }

    /// <summary>
    /// A shared memory's first block, one per process for its bytes (#1572): a realm that receives the memory through the
    /// structured clone, and a SharedArrayBuffer over it posted on its own, share its lock and waiters with the sender.
    /// </summary>
    private static SharedBlock SharedBlockOf(IWasmMemory memory) =>
        Realm.SharedBlockOf(memory.Bytes, bytes => new SharedBlock(bytes, (int)memory.Length, null));

    private T Get<T>(object handle) where T : class =>
        handle is JsObject instance && _objects.TryGetValue(instance, out var value) && value is T typed
            ? typed
            : throw new ArgumentException($"The argument is not a {typeof(T).Name.Replace("IWasm", "", StringComparison.Ordinal)}.");

    // An ArrayBuffer over the memory's own bytes (no copy), and one over a copy.
    private JsArrayBuffer Over(byte[] bytes)
    {
        var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, 0, null) { Data = bytes };
        buffer.ByteLength = bytes.Length;
        return buffer;
    }

    private JsArrayBuffer Buffer(byte[] bytes) => Over(bytes);

    /// <summary>The bytes a Uint8Array (or another view or buffer) shows, copied.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => throw Operations.TypeError("The argument is not a BufferSource."),
    };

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

    private static uint UInt(object value) => (uint)Operations.ToNumber(value);

    /// <summary>
    /// The waiter list of a shared memory's wait and notify instructions over the lock and waiters of its SharedArrayBuffers'
    /// block, so Atomics.wait, waitAsync and notify of the script and those of WebAssembly wake each other (#1312).
    /// </summary>
    private sealed class BlockWaiters(SharedBlock block) : IWasmWaiterList
    {
        public object Add(long address)
        {
            var waiter = new AtomicsWaiter((int)address, null);
            lock (block.Gate)
            {
                block.Waiters.Add(waiter);
            }

            return waiter;
        }

        public bool Wait(object waiter, int milliseconds)
        {
            var atomicsWaiter = (AtomicsWaiter)waiter;
            lock (block.Gate)
            {
                if (!atomicsWaiter.Notified)
                {
                    Monitor.Wait(block.Gate, milliseconds);
                }

                return atomicsWaiter.Notified;
            }
        }

        public bool Remove(long address, object waiter)
        {
            var atomicsWaiter = (AtomicsWaiter)waiter;
            lock (block.Gate)
            {
                block.Waiters.Remove(atomicsWaiter);
                return atomicsWaiter.Notified;
            }
        }

        public int Notify(long address, int count)
        {
            var woken = 0;
            lock (block.Gate)
            {
                for (var i = 0; i < block.Waiters.Count && woken < count;)
                {
                    var waiter = block.Waiters[i];
                    if (waiter.ByteIndex != address)
                    {
                        i++;
                        continue;
                    }

                    block.Waiters.RemoveAt(i);
                    waiter.Notified = true;
                    waiter.Resolve?.Invoke("ok");
                    woken++;
                }

                Monitor.PulseAll(block.Gate);
            }

            return woken;
        }
    }
}
