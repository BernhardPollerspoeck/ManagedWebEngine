using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Script.IL.Bindings;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>A realm of the own engine: the global object, the intrinsics and the limits of the running script.</summary>
internal sealed partial class Realm : IScriptRealm
{
    private readonly ILScriptEngine _engine;
    private readonly ScriptRealmOptions _options;
    private long _deadline;
    private long _statements;
    // The jobs of this realm that run now (Execute, RunCalledFromOtherRealm), nested ones counted too.
    private int _jobs;
    private int _depth;
    private bool _disposed;

    // The memory budget (contracts.md 9.102 "limits"): the realm's estimated memory of the running evaluation.
    private readonly long _maxMemory;
    private long _heapBaseline;
    private long _allocatedAtRecount;
    private long _retained;
    private int _collections;
    private long _nextForcedCollection;
    private bool _measuring;

    // While the bindings' own scripts install (RunBindingScript): no time, statement or memory limit of the page applies.
    private bool _settingUp;

    public Realm(ILScriptEngine engine, ScriptRealmOptions options)
    {
        _engine = engine;
        _options = options;
        _maxMemory = options.Limits.MaxMemoryBytes ?? long.MaxValue;
        ObjectPrototype = new JsObject(null) { ImmutablePrototype = true };
        FunctionPrototype = new NativePrototypeFunction(ObjectPrototype);
        var previous = Operations.CurrentRealm;
        Operations.CurrentRealm = this;
        try
        {
            ArrayPrototype = new JsArray(ObjectPrototype);
            StringPrototype = new JsStringObject(ObjectPrototype, string.Empty);
            NumberPrototype = new JsObject(ObjectPrototype) { Internal = 0.0 };
            BooleanPrototype = new JsObject(ObjectPrototype) { Internal = false };
            ErrorPrototype = new JsObject(ObjectPrototype);
            GlobalObject = new JsGlobalObject(ObjectPrototype);
            ThrowTypeError = new NativeFunction(this, string.Empty, 0, (_, _) => throw Operations.TypeError("'caller', 'callee', and 'arguments' properties may not be accessed on strict mode functions or the arguments objects for calls to them"));
            ThrowTypeError.Extensible = false;
            SetUpGlobals();
            var json = (JsObject)GlobalObject.GetOwn("JSON")!.Value;
            _jsonStringify = (JsFunction)json.GetOwn("stringify")!.Value;
            _jsonParse = (JsFunction)json.GetOwn("parse")!.Value;
            if (options.Debugger is { } debugHost)
            {
                DebugState = new ILDebugger(this, debugHost);
            }

            if (options.Document is not null)
            {
                // The DOM bindings over the document (contracts.md 9.102): DOMException, EventTarget and Event (#1473), the
                // window, its timers, dialogs, performance, the event classes, handlers and observers (#1475), AbortController
                // and AbortSignal (#1492).
                Bindings = new DomBindings(this, options.Document);
            }
            else if (options.Worker is not null || options.AudioWorklet is not null)
            {
                // A dedicated worker's global scope (#1493) or an AudioWorkletGlobalScope (#1511, #1571), as in Jint: the event
                // interfaces over a document no script can reach, no DOM.
                var scope = Url.TryParse(options.DocumentUrl, null, out var url) || Url.TryParse("about:blank", null, out url) ? url! : null!;
                Bindings = new DomBindings(this, new Document(scope), worker: true);
            }
        }
        finally
        {
            Operations.CurrentRealm = previous;
        }

        if (Bindings is not null && options.AudioWorklet is { } worklet)
        {
            // An AudioWorkletGlobalScope (#1511), as in Jint: the events and MessagePort for the processors' ports, no DOM, no
            // network; MessageEvent comes from the worklet's own script, which the messaging bindings then take.
            RunBindingScript("(() => " + AudioWorkletScript.MessageEventSource + ")", AudioWorkletScript.SourceUrl, []);
            InstallMessaging();
            _ = new AudioWorkletBindings(this, worklet);
        }
        else if (Bindings is not null)
        {
            // The network and data APIs (#1492): the streams' and the network's shared JavaScript, each a job of its own.
            Bindings.DataTransfers = new NetworkBindings(this, options.DocumentUrl);
            // Web Crypto (#1494) on the JavaScript shared with Jint, in window and worker realms as there; crypto.subtle only
            // in a secure context ([SecureContext]).
            Crypto = new CryptoBindings(this, options.SecureContext);
            // Web storage, cookies, IndexedDB, messaging and structuredClone (#1493): the shared JavaScript of Script.Bindings.
            // A worker has neither (as in Jint): web storage and IndexedDB stay with the window.
            if (options.Worker is null)
            {
                _ = new StorageBindings(this);
                // IndexedDB (#1623): installed on the first access to one of its global names.
                InstallLazily("indexeddb", () => _indexedDb = new IndexedDbBindings(this, Bindings));
            }

            InstallMessaging();
            // As in Jint, the canvas, WebGPU, WebGL, traversal, animations and media belong to the window: a worker's realm has no Document to wrap.
            if (options.Worker is null)
            {
                // The 2D canvas (#1495): getContext('2d') and its interfaces on the canvas's shared JavaScript.
                _ = new CanvasBindings(this);
                // WebGPU (#1495): navigator.gpu and getContext('webgpu'); its adapters and devices go with the realm.
                _gpu = new GpuBindings(this);
                // WebGL 1 and 2 (#1495): getContext('webgl', 'experimental-webgl', 'webgl2') beside the 2D context; installed on
                // first use (#1623).
                InstallWebGl();
                // DOM traversal (#1496): NodeFilter, TreeWalker and NodeIterator, the JavaScript Jint runs.
                RunBindingScript(TraversalScript.Source, TraversalScript.SourceUrl, []);
                // Web Animations (#1429, #1496): the JavaScript Jint runs, over the host's animation engine.
                _ = new AnimationBindings(this, Bindings);
                // The media APIs (#1202, #1205, #1206, #1496): the JavaScript Jint runs, over the host's media, media sources and key systems.
                _ = new MediaBindings(this, Bindings);
                // The Fullscreen API and the Permissions API (#1575): the JavaScript Jint runs, over the host's answers.
                _ = new FullscreenBindings(this, Bindings);
                // adoptedStyleSheets as an observable array (#1606), over the CSSOM accessors, as in Jint.
                RunBindingScript(AdoptedStyleSheetsScript.Source, AdoptedStyleSheetsScript.SourceUrl, []);
                _ = new PermissionsBindings(this);
                // Media Capture and Streams (#1506, #1578): the JavaScript Jint runs, over the host's capture devices.
                var capture = new MediaCaptureBindings(this, Bindings);
                // WebAuthn and the async Clipboard API (#1494), as in Jint only in a window and a secure context ([SecureContext]);
                // WebCodecs (#1512, #1578) likewise [SecureContext], as in Jint: an http page reaches no codec of the host.
                if (options.SecureContext)
                {
                    _ = new CredentialBindings(this);
                    _ = new ClipboardBindings(this);
                    var dom = Bindings;
                    InstallLazily("webcodecs", () => _ = new WebCodecsBindings(this, dom));
                }
                // Web Audio (#1510, #1579): the JavaScript Jint runs, over the audio graphs the host keeps.
                // Installed on the first access to one of its global names (#1623).
                var domBindings = Bindings;
                InstallLazily("webaudio", () => _ = new WebAudioBindings(this, domBindings, capture.StreamOf));
            }
        }

        if (Bindings is not null)
        {
            // WebAssembly (#1253, #1258, #1496) in window, worker and worklet realms (#1571), as in Jint: the JavaScript Jint
            // runs; no WebAssembly global without the host's engine. Installed on the first access to WebAssembly (#1623).
            if (Host.Wasm is { } wasm)
            {
                var timeout = options.Limits.WasmCallTimeout;
                InstallLazily("wasm", () => _wasm = new WasmBindings(this, wasm, timeout));
            }

            // crossOriginIsolated on the global of a window, worker or worklet scope, as in Jint (#1571).
            RunBindingScript("(isolated) => { Object.defineProperty(globalThis, 'crossOriginIsolated', { get: () => isolated, enumerable: true, configurable: true }); }",
                "managedwebengine:cross-origin-isolation", [options.CrossOriginIsolated]);
        }
    }

    // The WebAssembly API of a window, worker or worklet realm with the host's WebAssembly engine, once installed; null otherwise.
    private WasmBindings? _wasm;

    /// <summary>The WebAssembly API, installed now if it is still pending (#1623): null without the host's engine.</summary>
    private WasmBindings? WasmApi
    {
        get
        {
            _ = GlobalObject.GetOwn("WebAssembly");
            return _wasm;
        }
    }

    public JsObject ObjectPrototype { get; }

    /// <summary>Web Crypto of a window or worker realm, for the structured clone of a CryptoKey; null in a bare realm.</summary>
    private CryptoBindings? Crypto { get; }

    /// <summary>The DOM bindings of a realm with a document; null without one.</summary>
    public DomBindings? Bindings { get; }

    // The WebGPU bindings of a realm with a document, whose devices are released with the realm.
    private readonly GpuBindings? _gpu;

    /// <summary>The document of a realm with one.</summary>
    public Document? Document => _options.Document;

    // JSON.stringify and JSON.parse as the realm made them, for the tool values (a page may replace the global JSON).
    private readonly JsFunction _jsonStringify;
    private readonly JsFunction _jsonParse;

    public JsObject FunctionPrototype { get; }

    public JsObject ArrayPrototype { get; }

    public JsObject StringPrototype { get; }

    public JsObject NumberPrototype { get; }

    public JsObject BooleanPrototype { get; }

    public JsObject ErrorPrototype { get; }

    public JsObject GlobalObject { get; }

    public JsFunction ThrowTypeError { get; }

    public Dictionary<string, GlobalBinding> GlobalLexicals { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, JsObject> ErrorPrototypes { get; } = new(StringComparer.Ordinal);

    /// <summary>The template objects of the tagged templates, per site (the parsed node: one per source location).</summary>
    public Dictionary<Parser.TemplateLiteral, JsArray> TemplateObjects { get; } = new(ReferenceEqualityComparer.Instance);

    public IScriptHost Host => _options.Host;

    public JsObject MakeError(string name, string message)
    {
        var error = new JsError(ErrorPrototypes.GetValueOrDefault(name) ?? ErrorPrototype);
        error.SetHidden("message", message);
        error.SetStack((message.Length == 0 ? name : name + ": " + message) + error.Frames);
        return error;
    }

    // ----- Limits -----

    /// <summary>A call of <paramref name="function"/> (null: the top level of a script or module from <paramref name="origin"/>).</summary>
    public void EnterCall(ScriptFunctionObject? function, ScriptOrigin? origin = null)
    {
        _depth++;
        PushFrame(function, origin);
        if (_options.Limits.MaxRecursionDepth is { } max && _depth > max)
        {
            _depth--;
            throw new JsThrow(MakeError("RangeError", "Maximum call stack size exceeded"));
        }

        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _depth--;
            throw new JsThrow(MakeError("RangeError", "Maximum call stack size exceeded"));
        }

        Tick();
    }

    public void ExitCall() => _depth--;

    /// <summary>
    /// The stack check of a recursive built-in (JSON, Array.prototype.flat): a RangeError as for script calls, never a
    /// StackOverflowException, which would end the process.
    /// </summary>
    public void EnsureStack()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new JsThrow(MakeError("RangeError", "Maximum call stack size exceeded"));
        }
    }

    public void Tick()
    {
        _statements++;
        if (_options.Limits.MaxStatements is { } maxStatements && _statements > maxStatements && !_settingUp)
        {
            throw new ScriptLimitException($"The script ran more than {maxStatements} statements and was stopped.");
        }

        if ((_statements & 255) == 0)
        {
            TickChecks();
        }
    }

    // The time WebAssembly code ran in this realm so far, in stopwatch ticks (WasmTime).
    private long _wasmTicks;

    /// <inheritdoc/>
    public TimeSpan WasmTime => Stopwatch.GetElapsedTime(0, _wasmTicks);

    /// <summary>
    /// Moves the deadline of the running job by <paramref name="ticks"/> (stopwatch ticks): the time WebAssembly code ran, which
    /// counts to its own limit, not to the script's (#1258).
    /// </summary>
    internal void ExcludeFromTimeLimit(long ticks)
    {
        _wasmTicks += ticks;
        if (_deadline != long.MaxValue)
        {
            _deadline += ticks;
        }
    }

    /// <summary>The checks of every 256th tick, out of <see cref="Tick"/> so its common path stays small.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void TickChecks()
    {
        if (Stopwatch.GetTimestamp() > _deadline)
        {
            throw new ScriptLimitException($"The script ran longer than {_options.Limits.Timeout!.Value.TotalSeconds:0.###} s and was stopped.");
        }

        if (_options.Cancellation.IsCancellationRequested)
        {
            throw new ScriptLimitException("The script was cancelled.");
        }

        if (_maxMemory != long.MaxValue && !_settingUp)
        {
            CheckMemory(0);
        }
    }

    /// <summary>
    /// The direct check before a large allocation (an ArrayBuffer, a long string, a long array): the limit error when the
    /// realm's memory and <paramref name="bytes"/> together exceed the budget, before the memory is taken. Only while an
    /// evaluation of the realm runs: the host's own work with the realm's values is not charged.
    /// </summary>
    public void ChargeAllocation(long bytes)
    {
        if (bytes >= LargeAllocation && _measuring)
        {
            CheckMemory(bytes);
        }
    }

    /// <summary>Smaller allocations are left to the check in <see cref="Tick"/>.</summary>
    private const long LargeAllocation = 1 << 20;

    /// <summary>
    /// The realm's memory as estimated (contracts.md 9.102 "limits"): what was left after the last garbage collection plus
    /// everything the script's thread allocated since; over the budget, a full collection confirms it before the script stops.
    /// </summary>
    private void CheckMemory(long bytes)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (GC.CollectionCount(0) != _collections)
        {
            Recount(allocated);
        }

        if (_retained + (allocated - _allocatedAtRecount) + bytes <= _maxMemory)
        {
            return;
        }

        // Over the budget: dead objects of the older generations may still be counted. A full collection settles it, at most
        // once per eighth of the budget the script allocates (a large allocation always asks), so a realm near its budget
        // does not collect at every check; the realm may so exceed its budget by up to an eighth before it stops.
        if (bytes == 0 && allocated < _nextForcedCollection)
        {
            return;
        }

        if (bytes <= _maxMemory)
        {
            GC.Collect();
            allocated = GC.GetAllocatedBytesForCurrentThread();
            Recount(allocated);
            _nextForcedCollection = allocated + _maxMemory / 8;
        }

        if (_retained + bytes > _maxMemory)
        {
            throw new ScriptLimitException("The script used more memory than allowed and was stopped.");
        }
    }

    /// <summary>
    /// After a garbage collection: the realm keeps at most what the heap grew by since the evaluation began, and never more
    /// than it allocated itself (another thread's growth is not the realm's). A heap below the baseline means memory from
    /// before the evaluation was freed: the baseline goes down by it and the realm keeps what it held at the last recount.
    /// </summary>
    private void Recount(long allocated)
    {
        _collections = GC.CollectionCount(0);
        var heap = HeapSize();
        if (heap < _heapBaseline)
        {
            _heapBaseline = heap - Math.Min(_retained, heap);
        }

        _retained = Math.Min(_retained + (allocated - _allocatedAtRecount), heap - _heapBaseline);
        _allocatedAtRecount = allocated;
    }

    private static long HeapSize()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    private void ResetMemory()
    {
        _heapBaseline = HeapSize();
        _collections = GC.CollectionCount(0);
        _allocatedAtRecount = GC.GetAllocatedBytesForCurrentThread();
        _nextForcedCollection = _allocatedAtRecount;
        _retained = 0;
        _measuring = true;
    }

    // ----- The contract -----

    public ScriptResult Evaluate(ScriptSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var preparedAt = (Stopwatch.GetTimestamp(), CompileTime.Now());
        var parsed = _engine.Parse(source.Text);
        if (parsed.Error is { } syntax)
        {
            return NotRun(source.Url, preparedAt, new ScriptError(ScriptErrorKind.Syntax, "SyntaxError: " + syntax.Message, null, source.Url,
                syntax.Position.Line + source.LineOffset, syntax.Position.Column + 1) { Name = "SyntaxError" });
        }

        FunctionCode code;
        try
        {
            // With a debugger the script is compiled with sequence points, outside the engine's cache of compiled scripts.
            code = DebugState is { } debugger
                ? CompileTime.Measure(() => Compiler.CompileProgram(parsed.Program!, source.Text, debugger.Parsed(source.Url, source.Text, source.LineOffset, parsed.Program!)))
                : _engine.Compile(parsed.Program!, source.Text);
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            return NotRun(source.Url, preparedAt, new ScriptError(ScriptErrorKind.Syntax, "SyntaxError: " + notSupported.Message, null, source.Url, 0, 0) { Name = "SyntaxError" });
        }
        catch (InvalidOperationException compileError)
        {
            return NotRun(source.Url, preparedAt, new ScriptError(ScriptErrorKind.Syntax, "SyntaxError: This control flow is not supported yet (" + compileError.Message + ")", null, source.Url, 0, 0) { Name = "SyntaxError" });
        }

        return RunReported(source.Url, scriptUrl: source.Url, preparedAt: preparedAt, body: () =>
        {
            var previousUrl = _scriptUrl;
            _scriptUrl = source.Url;
            EnterCall(null, new ScriptOrigin(source.Url, source.LineOffset));
            DebugState?.Enter(null, GlobalObject);
            try
            {
                return code(null, GlobalObject, [], Undefined.Value);
            }
            finally
            {
                DebugState?.Exit();
                ExitCall();
                _scriptUrl = previousUrl;
            }
        });
    }

    /// <summary>
    /// <c>importScripts</c> in a worker (#1493): the classic script runs in the global scope at once; its syntax error or
    /// exception is thrown to the caller, as in Jint.
    /// </summary>
    public void RunImportedScript(ScriptSource source)
    {
        var parsed = _engine.Parse(source.Text);
        if (parsed.Error is { } syntax)
        {
            throw new JsThrow(MakeError("SyntaxError", syntax.Message));
        }

        FunctionCode code;
        try
        {
            // As a classic script: with a debugger it has sequence points and is a script of the Sources tab.
            code = DebugState is { } debugger
                ? CompileTime.Measure(() => Compiler.CompileProgram(parsed.Program!, source.Text, debugger.Parsed(source.Url, source.Text, source.LineOffset, parsed.Program!)))
                : _engine.Compile(parsed.Program!, source.Text);
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
        }
        catch (InvalidOperationException compileError)
        {
            throw new JsThrow(MakeError("SyntaxError", "This control flow is not supported yet (" + compileError.Message + ")"));
        }

        var previousUrl = _scriptUrl;
        _scriptUrl = source.Url;
        // A frame of its own (Realm.Frames.cs): its functions know the imported script as their origin, not importScripts' binding script.
        EnterCall(null, new ScriptOrigin(source.Url, source.LineOffset));
        DebugState?.Enter(null, GlobalObject);
        try
        {
            code(null, GlobalObject, [], Undefined.Value);
        }
        finally
        {
            DebugState?.Exit();
            ExitCall();
            _scriptUrl = previousUrl;
        }
    }

    public ScriptResult Invoke(ScriptCallback callback, IReadOnlyList<object?>? arguments = null)
    {
        if (callback is HostCallback hostCallback)
        {
            _enteringMicrotask = hostCallback.Microtask;
            return RunReported(_options.DocumentUrl, () => hostCallback.Body(arguments ?? []));
        }

        if (callback is not Callback { Function: var function } scriptCallback)
        {
            return new ScriptResult(new ScriptError(ScriptErrorKind.Runtime, "TypeError: The callback is not a function of this realm", null, _options.DocumentUrl, 0, 0) { Name = "TypeError" });
        }

        // The arguments become values of this realm inside its job: a WebAssembly.Module or Memory of a message is made by the
        // realm's WebAssembly script (#1572), which runs under the job's limits like any script. A value that cannot be
        // received (a DataCloneError) still goes to the caller, as before.
        _enteringMicrotask = scriptCallback.Microtask;
        DomException? cloneError = null;
        var result = RunReported(_options.DocumentUrl, () =>
        {
            object[] args;
            try
            {
                args = arguments?.Select(FromHost).ToArray() ?? [];
            }
            catch (DomException error)
            {
                cloneError = error;
                return Undefined.Value;
            }

            return function.Call(Undefined.Value, args);
        });
        return cloneError is null ? result : throw cloneError;
    }

    /// <summary>
    /// Runs <paramref name="call"/>, this realm's code called from another realm's code (a frame's event dispatch calling the
    /// parent's listener, #1638), with this realm current, so the code's global names are its own.
    /// A realm without a running job of its own gets fresh limits for it, as a job would.
    /// </summary>
    public object RunCalledFromOtherRealm(Func<object> call)
    {
        var previous = Operations.CurrentRealm;
        if (_jobs == 0)
        {
            _deadline = _options.Limits.Timeout is { } timeout
                ? Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency)
                : long.MaxValue;
            _statements = 0;
        }

        _jobs++;
        Operations.CurrentRealm = this;
        try
        {
            return call();
        }
        finally
        {
            _jobs--;
            Operations.CurrentRealm = previous;
        }
    }

    public void DefineGlobal(string name, object? value)
    {
        var previous = Operations.CurrentRealm;
        Operations.CurrentRealm = this;
        try
        {
            GlobalObject.DefineOwn(name, new PropertySlot(FromHost(value), PropertyFlags.Writable | PropertyFlags.Configurable));
        }
        finally
        {
            Operations.CurrentRealm = previous;
        }
    }

    // The IndexedDB bindings of a realm with a document: their open transactions end with the realm (#1565).
    // Null until the page first reaches IndexedDB (#1623).
    private IndexedDbBindings? _indexedDb;

    /// <summary>The realm's document is gone (<see cref="Dispose"/>): its bindings and natives no longer act (#1582).</summary>
    internal bool Disposed => _disposed;

    public void Dispose()
    {
        _disposed = true;
        _gpu?.Dispose();
        _indexedDb?.AbortOpenTransactions();
        _wasm?.Dispose();
        GlobalLexicals.Clear();
        _handles.Clear();
        FailPendingPromises();
    }

    /// <summary>
    /// Runs a callback of the bindings (an event listener) and reports what it throws (HTML "report the exception"); the caller
    /// goes on. Inside a running job of the realm (a script's dispatchEvent) it runs in that job, under its limits; a hit limit
    /// ends the whole job. Otherwise (an event the engine fires) it is a job of its own, as <see cref="Invoke"/>.
    /// </summary>
    public void RunCallback(Func<object> body)
    {
        if (ReferenceEquals(Operations.CurrentRealm, this))
        {
            try
            {
                body();
            }
            catch (JsThrow thrown)
            {
                var report = ErrorOf(thrown.Value, _scriptUrl ?? _options.DocumentUrl);
                Bindings?.ReportUncaught(thrown.Value, report);
                Host.ReportError(report);
            }

            return;
        }

        if (Execute(_options.DocumentUrl, body, out _, out var thrownValue) is { } error)
        {
            if (thrownValue is not null)
            {
                Bindings?.ReportUncaught(thrownValue, error);
            }

            Host.ReportError(error);
        }
    }

    private ScriptResult Run(string url, Func<object> body, (long Timestamp, long CompileTime)? preparedAt = null) =>
        new(Execute(url, body, out _, out _, scriptUrl: url, preparedAt));

    /// <summary>
    /// A script that ended before its job, with a syntax error or a construct the compiler refuses (#1650): its parse and
    /// compile from <paramref name="preparedAt"/> on still go to the host as the script's time, all of it compiling.
    /// </summary>
    private ScriptResult NotRun(string url, (long Timestamp, long CompileTime) preparedAt, ScriptError error)
    {
        if (!_settingUp && !ReferenceEquals(Operations.CurrentRealm, this))
        {
            Host.ScriptRan(preparedAt.Timestamp, Stopwatch.GetTimestamp(), url, CompileTime.Now() - preparedAt.CompileTime);
        }

        return new ScriptResult(error);
    }

    /// <summary>
    /// Runs a script or a callback of the host as a job; a JavaScript exception it did not catch goes to the bindings' "report
    /// an exception" (the error event at the window) before the result goes back to the host.
    /// </summary>
    private ScriptResult RunReported(string url, Func<object> body, string? scriptUrl = null, (long Timestamp, long CompileTime)? preparedAt = null)
    {
        var error = Execute(url, body, out _, out var thrown, scriptUrl, preparedAt);
        if (error is not null && thrown is not null && Bindings is { } bindings && !_disposed)
        {
            bindings.ReportUncaught(thrown, error);
        }

        return new ScriptResult(error);
    }

    /// <summary>
    /// Runs <paramref name="body"/> as a job of the realm under its limits: its value, or the error it ended with and, for a
    /// thrown JavaScript value, that value. An outermost job reports its time to the host (<see cref="IScriptHost.ScriptRan"/>,
    /// the page's script time, #1613) with <paramref name="scriptUrl"/>, the URL of the script it runs (null for a callback),
    /// as Jint does; the realm's set-up is not the page's script.
    /// </summary>
    private ScriptError? Execute(string url, Func<object> body, out object? value, out object? thrown, string? scriptUrl = null,
        (long Timestamp, long CompileTime)? preparedAt = null)
    {
        value = null;
        thrown = null;
        var previous = Operations.CurrentRealm;
        var outermost = !ReferenceEquals(previous, this);
        Operations.CurrentRealm = this;
        var depth = _depth;
        var frames = DebugState?.Frames.Count ?? 0;
        // A tool's call while the realm is paused (an evaluation on a frame, a getter of a scope, a description) is a job of
        // its own under fresh limits, as an outermost one; the paused job's limits come back afterwards.
        var inPause = !outermost && DebugState?.IsPaused == true;
        var pausedLimits = inPause ? SaveLimits() : default;
        var started = outermost && !_settingUp ? Stopwatch.GetTimestamp() : 0;
        var compileStarted = started != 0 ? CompileTime.Now() : 0;
        if (preparedAt is { } prepared && started != 0)
        {
            // A classic script's parse and compile before its job are part of its time (#1650).
            (started, compileStarted) = prepared;
        }

        if (started != 0 && scriptUrl is null)
        {
            ForgetFirstCall(depth);
        }

        if (outermost || inPause)
        {
            _deadline = _options.Limits.Timeout is { } timeout && !_settingUp
                ? Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency)
                : long.MaxValue;
            _statements = 0;
            if (_maxMemory != long.MaxValue && !_settingUp)
            {
                ResetMemory();
            }
        }

        _jobs++;
        try
        {
            if (outermost)
            {
                var microtask = _enteringMicrotask;
                _enteringMicrotask = 0;
                Bindings?.Entering(microtask);
            }

            value = body();
            return null;
        }
        catch (JsThrow thrownValue)
        {
            thrown = thrownValue.Value;
            return ErrorOf(thrownValue.Value, url);
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            return new ScriptError(ScriptErrorKind.Syntax, "SyntaxError: " + notSupported.Message, null, url, 0, 0) { Name = "SyntaxError" };
        }
        catch (ScriptLimitException limit)
        {
            return new ScriptError(ScriptErrorKind.Limit, limit.Message, null, url, 0, 0);
        }
        catch (InsufficientExecutionStackException)
        {
            return new ScriptError(ScriptErrorKind.Runtime, "RangeError: Maximum call stack size exceeded", null, url, 0, 0) { Name = "RangeError" };
        }
        catch (Exception internalError) when (internalError is not OutOfMemoryException)
        {
            // A defect of the skeleton (a construct it compiles wrongly, e.g. a jump out of a finally block in a function
            // compiled on its first call) ends the script with an error naming it; the host and the realm go on.
            return new ScriptError(ScriptErrorKind.Runtime,
                $"Error: internal error of the own engine (Script.IL): {internalError.GetType().Name}: {internalError.Message}", null, url, 0, 0) { Name = "Error" };
        }
        finally
        {
            _jobs--;
            _depth = depth;
            DebugState?.TrimFrames(frames);
            if (outermost && !_disposed)
            {
                DebugState?.EndOfJob();
                EndOfJob();
            }

            if (outermost)
            {
                _measuring = false;
            }

            if (inPause)
            {
                RestoreLimits(pausedLimits);
            }

            Operations.CurrentRealm = previous;
            if (started != 0)
            {
                Host.ScriptRan(started, Stopwatch.GetTimestamp(), scriptUrl ?? FirstCallUrl(depth), CompileTime.Now() - compileStarted);
            }
        }
    }

    /// <summary>The report of an uncaught exception of the running script (reportError, #1475).</summary>
    public ScriptError ErrorFor(object value) => ErrorOf(value, _scriptUrl ?? _options.DocumentUrl);

    /// <summary>A value's string for a report; "exception" when converting it throws.</summary>
    public string SafeText(object value) => SafeString(value);

    private ScriptError ErrorOf(object value, string url)
    {
        if (value is JsObject { Internal: "Error" } error and not JsStringObject)
        {
            var name = SafeString(Operations.Get(error, "name"));
            var message = SafeString(Operations.Get(error, "message"));
            // The console shows the frames below the message (#1449, as Jint's): those the error was made with, and its place, whose
            // URL also decides whether an error of another origin's script is muted.
            if (error is JsError made)
            {
                var (placeUrl, line, column) = made.Location ?? (url, 0, 0);
                return new ScriptError(ScriptErrorKind.Runtime, message.Length > 0 ? $"{name}: {message}" : name,
                    made.Frames == AnonymousFrame ? null : made.Frames.TrimStart('\n'), placeUrl, line, column) { Name = name };
            }

            return new ScriptError(ScriptErrorKind.Runtime, message.Length > 0 ? $"{name}: {message}" : name, null, url, 0, 0) { Name = name };
        }

        // A thrown object of another kind (test262's Test262Error): its constructor's name is the error's name.
        var constructorName = value is JsObject thrown && SafeGet(thrown, "constructor") is JsObject constructor
            && SafeGet(constructor, "name") is string { Length: > 0 } ctorName ? ctorName : null;
        return new ScriptError(ScriptErrorKind.Runtime, "Uncaught " + SafeString(value), null, url, 0, 0) { Name = constructorName };
    }

    private static object? SafeGet(JsObject o, string key)
    {
        try
        {
            return Operations.Get(o, key);
        }
        catch (JsThrow)
        {
            return null;
        }
    }

    private static string SafeString(object value)
    {
        try
        {
            return Operations.ToString(value);
        }
        catch (JsThrow)
        {
            return "[object]";
        }
    }

    // ----- Host values -----

    /// <summary>
    /// A function of this realm as a callback the host keeps and later runs through <see cref="Invoke"/> (timers, frames, a
    /// request's completion, a WebSocket's events).
    /// </summary>
    public ScriptCallback CallbackOf(JsFunction function) => new Callback(function);

    /// <summary>
    /// Evaluates a script of the bindings (a function expression of Script.Bindings) as a job of the realm and calls the
    /// function it evaluates to with <paramref name="arguments"/>: its result. Not under the page's time, statement and memory
    /// limits (as Jint's setup): a short limit or a busy machine must not stop a document's realm from being set up. A failure
    /// is a defect of the bindings, never of the page, so it throws.
    /// </summary>
    public object RunBindingScript(string text, string url, object[] arguments)
    {
        // Evaluated as the tool evaluations are (the completion value, no CSP check: it is the engine's own script). A binding
        // group installed on first access (#1623) runs it inside the page's script: the setting up ends with the group.
        var settingUp = _settingUp;
        _settingUp = true;
        ScriptError? error;
        object? value;
        try
        {
            // Its frames carry the script's managedwebengine: URL, which the console's stacks leave out (ScriptRunner), as for Jint.
            error = Execute(url, () =>
            {
                var function = CompileAndRunEval(text, false, null, false, null, new ScriptOrigin(url, 0));
                // Its body runs once per realm: interpreted, not compiled to machine code (#1590).
                if (function is ScriptFunctionObject { Template: { IsAsync: false, IsGenerator: false } template })
                {
                    template.RunsOnce = true;
                }

                return Operations.Call(function, Undefined.Value, arguments, url);
            }, out value, out _);
        }
        finally
        {
            _settingUp = settingUp;
        }

        return error is null ? value! : throw new InvalidOperationException($"{url}: {error.Message}");
    }

    /// <summary>A script function the host keeps.</summary>
    private sealed class Callback(JsFunction function) : ScriptCallback
    {
        public JsFunction Function { get; } = function;

        /// <summary>The number of the microtask it was queued as (<see cref="QueueMicrotask"/>); 0 for any other callback.</summary>
        public long Microtask { get; set; }
    }

    private long _lastMicrotask;

    // The microtask the next outermost job runs (Invoke), for the bindings' Entering; 0 for a script or any other callback.
    private long _enteringMicrotask;

    /// <summary>
    /// Hands a callback to the host as a microtask, numbered from 1 per realm in queue order, and returns its number. The host
    /// runs microtasks in that order and drops them only all at once, so the bindings can tell a dropped one (#1475).
    /// </summary>
    public long QueueMicrotask(ScriptCallback callback)
    {
        var number = ++_lastMicrotask;
        switch (callback)
        {
            case Callback script:
                script.Microtask = number;
                break;
            case HostCallback host:
                host.Microtask = number;
                break;
        }

        Host.QueueMicrotask(callback);
        return number;
    }

    /// <summary>
    /// A callback of the bindings the host keeps, whose arguments are host values (an observer's entries, an idle callback's
    /// deadline): the bindings convert them themselves when the host runs it through <see cref="Invoke"/>.
    /// </summary>
    public ScriptCallback CallbackOf(Func<IReadOnlyList<object?>, object> body) => new HostCallback(body);

    private sealed class HostCallback(Func<IReadOnlyList<object?>, object> body) : ScriptCallback
    {
        public Func<IReadOnlyList<object?>, object> Body { get; } = body;

        public long Microtask { get; set; }
    }

    /// <summary>JSON.stringify as the realm made it: the text, or undefined for a value JSON does not represent.</summary>
    public object JsonStringify(object value) => _jsonStringify.Call(Undefined.Value, [value]);

    /// <summary>JSON.parse as the realm made it.</summary>
    public object JsonParse(string text) => _jsonParse.Call(Undefined.Value, [text]);

    /// <summary>The URL of the realm's document, for the bindings' reports.</summary>
    public string DocumentUrl => _options.DocumentUrl;

    // A host value in this realm; null is JavaScript's null, as in Jint (the service worker scripts test a result for null, #1493).
    private object FromHost(object? value) => value switch
    {
        null => null!,
        bool b => b,
        int i => (double)i,
        double d => d,
        string s => s,
        ScriptFunction function => new NativeFunction(this, string.Empty, 0, (_, args) => FromHost(function(args.Select(ToHost).ToArray()))),
        Callback callback => callback.Function,
        // A message callback's argument (IScriptRealm.Invoke): the structured clone's value in this realm.
        StructuredData data => DeserializeValue(data),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private object? ToHost(object value) => value switch
    {
        Undefined or null => null,
        bool or double or string => value,
        JsFunction function => new Callback(function),
        JsSymbol symbol => symbol.ToString(),
        _ => Operations.ToString(value),
    };

    /// <summary>Function.prototype: a function that returns undefined.</summary>
    private sealed class NativePrototypeFunction(JsObject prototype) : JsFunction(prototype)
    {
        public override bool IsConstructor => false;

        public override object Call(object thisValue, object[] arguments) => Undefined.Value;
    }
}
