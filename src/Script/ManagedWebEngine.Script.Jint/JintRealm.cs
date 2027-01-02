using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Acornima;
using Jint;
using Jint.Native;
using Jint.Native.Error;
using Jint.Native.Json;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Script.Jint.Bindings;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm of one document on its own Jint engine. Jint resets its constraints (statements, time) for every script;
/// <see cref="Invoke"/> and <see cref="EvaluateModule"/> reset them themselves, so every evaluation and callback gets the full
/// budget. Module scripts run on Jint's module support: <see cref="HostModuleLoader"/> resolves and fetches through the host,
/// and Jint's own module cache per engine is the realm's module map (one evaluation per URL).
/// </summary>
internal sealed partial class JintRealm : IScriptRealm
{
    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly string _documentUrl;

    // How many evaluations, callbacks and listener calls are running (a listener can run inside a script: dispatchEvent).
    private int _depth;

    // The text of the module script EvaluateModule is running, by its key, while it runs.
    private readonly Dictionary<string, string> _entryTexts = new(StringComparer.Ordinal);

    // Inline module scripts run under a key of their own (they are never in the module map); the key's document URL.
    private readonly Dictionary<string, string> _inlineUrls = new(StringComparer.Ordinal);
    private int _inlineModules;

    // The base URL of a module whose response came from another URL (a redirect), by its key.
    private readonly Dictionary<string, string> _baseUrls = new(StringComparer.Ordinal);

    // The DOM bindings (null without a document), and the number of the last microtask handed to the host.
    private readonly DomBindings? _bindings;
    private long _lastMicrotask;

    // Workers and messaging (null in a realm without the DOM bindings' events).
    private readonly MessagingBindings? _messaging;
    private readonly StreamsBindings? _streams;
    private readonly GpuBindings? _gpu;
    private readonly CryptoBindings? _crypto;
    private readonly WasmBindings? _wasm;
    private readonly IndexedDbBindings? _indexedDb;

    // The realm's time limit: a script's own time, without the time WebAssembly code runs inside it (#1258).
    private readonly ScriptTimeLimit _timeLimit;
    private readonly TimeSpan? _wasmCallTimeout;
    private readonly bool _isWorker;
    private bool _crossOriginIsolated;

    public JintRealm(ScriptRealmOptions options)
    {
        _host = options.Host;
        _documentUrl = options.DocumentUrl;
        var limits = options.Limits;
        _isWorker = options.Worker is not null;
        // The install scripts of the bindings below are the engine's own setup, not under the page's time limit.
        var timeLimit = new ScriptTimeLimit(limits.Timeout) { SettingUp = true };
        _timeLimit = timeLimit;
        var stackLimit = new ScriptStackLimit();
        _wasmCallTimeout = limits.WasmCallTimeout;
        _engine = new Engine(engineOptions =>
        {
            engineOptions.EnableModules(new HostModuleLoader(this));
            engineOptions.UseHostFactory(_ => new CompilationCheckingHost(options.Host, ImportMetaUrl));
            if (options.Debugger is not null)
            {
                engineOptions.DebugMode(true);
                engineOptions.Debugger.StatementHandling = global::Jint.Runtime.Debugger.DebuggerStatementHandling.Script;
            }

            if (options.Cancellation.CanBeCanceled)
            {
                engineOptions.CancellationToken(options.Cancellation);
            }

            engineOptions.Constraint(timeLimit);

            if (limits.MaxStatements is { } statements)
            {
                engineOptions.MaxStatements((int)Math.Min(statements, int.MaxValue));
            }

            // The memory the script holds, not what it allocated (#1450, ScriptMemoryLimit).
            if (limits.MaxMemoryBytes is { } memory)
            {
                engineOptions.Constraint(new ScriptMemoryLimit(memory));
            }

            // Deep recursion is a catchable RangeError when the thread's stack runs low (#1450): Jint's stack guard on calls
            // (0: never continue on another thread's stack, throw at once) and ScriptStackLimit before every statement.
            engineOptions.Constraints.MaxExecutionStackCount = 0;
            engineOptions.Constraint(stackLimit);

            // An explicit call depth stays Jint's hard limit, which stops the script (ScriptErrorKind.Limit).
            if (limits.MaxRecursionDepth is { } depth)
            {
                engineOptions.LimitRecursion(depth);
            }
        });
        stackLimit.RangeError = (ErrorConstructor)_engine.Global.Get("RangeError");
        if (options.Debugger is { } debugHost)
        {
            _debugger = new JintDebugger(this, debugHost);
        }

        CaptureCloneIntrinsics();
        FunctionSourceText.Install(_engine);
        BoundFunctionBind.Install(_engine);
        DefineStandardGlobals();
        if (options.Document is { } document)
        {
            _bindings = new DomBindings(_engine, _host, document, CallListener, ReportUncaught, QueueMicrotask);
            _streams = new StreamsBindings(_engine);
            _bindings.DataTransfers = new NetworkBindings(_engine, _host, _documentUrl, _streams.Internals);
            _crypto = new CryptoBindings(_engine, options.SecureContext);
            _messaging = new MessagingBindings(_engine, _host, this, _documentUrl, null);
            _streams.UseMessageChannel(_engine.Global.Get("MessageChannel"));
            _bindings.WindowObject = _messaging.WindowObject;
            _bindings.Realm = this;
            RegisterDocument(document);
            var canvas = new CanvasBindings(_engine, _host);
            _ = new TraversalBindings(_engine);
            _gpu = new GpuBindings(_engine, _host);
            _ = new WebGlBindings(_engine, _host);
            _ = new StorageBindings(_engine, _host);
            _indexedDb = new IndexedDbBindings(_engine, _host, this);
            _ = new MediaBindings(_engine, _host, _bindings);
            _ = new FullscreenBindings(_engine, _host, _bindings);
            // adoptedStyleSheets as an observable array (#1606), over the CSSOM accessors.
            _bindings.MakeAdoptedStyleSheetsObservable();
            // Web Audio (#1510): AudioContext, OfflineAudioContext and the standard nodes on the host's graph.
            _ = new WebAudioBindings(_engine, _host, this);
            _ = new AnimationBindings(_engine, _host, _bindings);
            // The Permissions API (#1504): navigator.permissions.query for camera, microphone and display-capture.
            _ = new PermissionsBindings(_engine, _host);
            // Media Capture and Streams (#1506): navigator.mediaDevices, MediaStream, MediaStreamTrack and srcObject.
            _ = new MediaCaptureBindings(_engine, _host, this);
            // WebAuthn (#1386): [SecureContext], so an http page has no navigator.credentials and no PublicKeyCredential.
            if (options.SecureContext)
            {
                // WebCodecs (#1512): [SecureContext] too, as in Chrome; an http page reaches no codec of the media process.
                _ = new WebCodecsBindings(_engine, _host, canvas);
                _ = new CredentialBindings(_engine, _host);
                // The async Clipboard API (#1423): [SecureContext] as well.
                _ = new ClipboardBindings(_engine, _host);
            }

            DefineCrossOriginIsolation(options.CrossOriginIsolated, window: true);
            DefineDialogs();
        }
        else if (options.Worker is { } worker)
        {
            // A worker's global scope: the events of the DOM bindings over a document no script can reach, no DOM.
            var scope = Url.TryParse(_documentUrl, null, out var url) || Url.TryParse("about:blank", null, out url) ? url! : null!;
            _bindings = new DomBindings(_engine, _host, new Dom.Document(scope), CallListener, ReportUncaught, QueueMicrotask, worker: true);
            _streams = new StreamsBindings(_engine);
            _ = new NetworkBindings(_engine, _host, _documentUrl, _streams.Internals);
            _crypto = new CryptoBindings(_engine, options.SecureContext);
            _messaging = new MessagingBindings(_engine, _host, this, _documentUrl, worker);
            _streams.UseMessageChannel(_engine.Global.Get("MessageChannel"));
            DefineCrossOriginIsolation(options.CrossOriginIsolated, window: false);
        }
        else if (options.AudioWorklet is { } worklet)
        {
            // An AudioWorkletGlobalScope (#1511): the events and MessagePort for the processors' ports, no DOM, no network.
            var scope = Url.TryParse(_documentUrl, null, out var url) || Url.TryParse("about:blank", null, out url) ? url! : null!;
            _bindings = new DomBindings(_engine, _host, new Dom.Document(scope), CallListener, ReportUncaught, QueueMicrotask, worker: true);
            _engine.Evaluate(AudioWorkletScript.MessageEventSource, AudioWorkletScript.SourceUrl);
            _messaging = new MessagingBindings(_engine, _host, this, _documentUrl, null);
            _ = new AudioWorkletBindings(_engine, this, worklet);
            // The rendering thread may not block (Web Audio 1.32.1, [[CanBlock]] false): Atomics.wait throws as in a window, so a
            // module or process() cannot hold the scope's lock beyond the script limits; a SharedArrayBuffer only when isolated.
            DefineCrossOriginIsolation(options.CrossOriginIsolated, window: true);
        }

        // performance (#1288): High Resolution Time, the Performance Timeline and User Timing, in every realm with its own time
        // origin; after the DOM and messaging bindings, whose DOMException, EventTarget and structured clone it uses.
        _ = new PerformanceBindings(_engine, _host, this, ReportUncaught, window: options.Document is not null);

        // WebAssembly in window and worker realms (#1253); no WebAssembly global without the host's engine.
        if (_bindings is not null && _host.Wasm is { } wasm)
        {
            _wasm = new WasmBindings(_engine, _host, wasm, _timeLimit, _wasmCallTimeout, CreateSharedBuffer);
        }

        _timeLimit.SettingUp = false;
    }

    /// <summary>
    /// <c>crossOriginIsolated</c> on the global; without isolation no <c>SharedArrayBuffer</c> constructor on the global (as
    /// in Chrome). A window's thread may not block: there <c>Atomics.wait</c> throws a TypeError, as in browsers.
    /// </summary>
    private void DefineCrossOriginIsolation(bool isolated, bool window)
    {
        _crossOriginIsolated = isolated;
        _engine.Evaluate($$"""
            (function (g, isolated, window) {
              Object.defineProperty(g, 'crossOriginIsolated', { get: () => isolated, enumerable: true, configurable: true });
              if (!isolated) delete g.SharedArrayBuffer;
              if (window) {
                const wait = { wait() { throw new TypeError('Atomics.wait cannot be called in this context'); } }.wait;
                Object.defineProperty(Atomics, 'wait', { value: wait, writable: true, enumerable: false, configurable: true });
              }
            })(globalThis, {{(isolated ? "true" : "false")}}, {{(window ? "true" : "false")}});
            """);
    }

    public ScriptResult Evaluate(ScriptSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _bindings?.Entering(0);
        // Jint has no line offset option: leading line breaks move every reported position by the offset.
        var text = source.LineOffset > 0 ? new string('\n', source.LineOffset) + source.Text : source.Text;
        var started = Entered(source.Url, out var previousUrl);
        _depth++;
        try
        {
            var prepared = FunctionSourceText.PrepareScript(BigIntAssignmentRewriter.RewriteForJint(text, module: false), source.Url);
            ScriptParsing(source, source.Url, prepared.Program!);
            _engine.Execute(prepared);
            return ScriptResult.Success;
        }
        catch (Exception exception) when (ToError(exception, source.Url) is { } error)
        {
            return new ScriptResult(error);
        }
        finally
        {
            _depth--;
            Left(started, previousUrl);
        }
    }

    public ScriptResult EvaluateModule(ScriptSource source, bool inline = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        _bindings?.Entering(0);
        var text = source.LineOffset > 0 ? new string('\n', source.LineOffset) + source.Text : source.Text;
        var key = source.Url;
        if (inline)
        {
            key = $"{source.Url}#inline-module-{++_inlineModules}";
            _inlineUrls[key] = source.Url;
        }

        _entryTexts[key] = text;
        if (source.BaseUrl is { } baseUrl && baseUrl != key)
        {
            _baseUrls[key] = baseUrl;
        }

        var started = Entered(source.Url, out var previousUrl);
        _depth++;
        try
        {
            _engine.Constraints.Reset();
            _engine.Modules.Import(key);
            return ScriptResult.Success;
        }
        catch (Exception exception) when (ToError(exception, source.Url) is { } error)
        {
            return new ScriptResult(error);
        }
        finally
        {
            _depth--;
            Left(started, previousUrl);
            _entryTexts.Remove(key);
        }
    }

    /// <inheritdoc/>
    public TimeSpan WasmTime => _timeLimit.WasmTime;

    public ScriptResult Invoke(ScriptCallback callback, IReadOnlyList<object?>? arguments = null)
    {
        if (callback is not JintCallback jint)
        {
            throw new ArgumentException("The callback does not belong to this realm.", nameof(callback));
        }

        _bindings?.Entering(jint.Microtask);
        var started = Entered(jint.ScriptUrl, out var previousUrl);
        _depth++;
        try
        {
            _engine.Constraints.Reset();
            if (jint.Native is { } native)
            {
                native(arguments ?? []);
            }
            else if (jint.Code is { } code)
            {
                _engine.Execute(Engine.PrepareScript(code, _documentUrl));
            }
            else
            {
                _engine.Invoke(jint.Function, arguments is null ? jint.Arguments : arguments.Select(a => ToJs(a, "argument")).ToArray());
            }

            // The promise jobs the callback queued (a timer that resolves a promise): Jint runs them after a script, not
            // after a call.
            RunPromiseJobs(_engine);

            return ScriptResult.Success;
        }
        catch (Exception exception) when (ToError(exception, _documentUrl) is { } error)
        {
            return new ScriptResult(error);
        }
        finally
        {
            _depth--;
            Left(started, previousUrl);
        }
    }

    /// <summary>The URL of the script running now (its listener's or callback's script for those), null if unknown.</summary>
    private string? RunningScriptUrl
    {
        get => _bindings?.ScriptUrl;
        set
        {
            if (_bindings is not null)
            {
                _bindings.ScriptUrl = value;
            }
        }
    }

    /// <summary>
    /// An outermost script, callback or listener starts (not one inside a running script): notes its script URL and returns its
    /// start for <see cref="IScriptHost.ScriptRan"/>; 0 inside a running script.
    /// </summary>
    private long Entered(string? scriptUrl, out string? previousUrl)
    {
        previousUrl = RunningScriptUrl;
        if (_depth > 0)
        {
            return 0;
        }

        RunningScriptUrl = scriptUrl ?? previousUrl;
        return Stopwatch.GetTimestamp();
    }

    /// <summary>The end of what <see cref="Entered"/> started: reports an outermost one's time to the host.</summary>
    private void Left(long started, string? previousUrl)
    {
        if (started == 0)
        {
            return;
        }

        var url = RunningScriptUrl;
        RunningScriptUrl = previousUrl;
        _host.ScriptRan(started, Stopwatch.GetTimestamp(), url);
    }

    /// <summary>
    /// Calls an event listener (DOM "inner invoke"): what it throws is reported to the console as an uncaught error and the
    /// dispatch goes on. Called by the engine (input, loading) it runs under the full limits, and Jint's promise jobs run
    /// after it; inside a running script (dispatchEvent) it shares that script's limits, and a hit limit stops the script.
    /// </summary>
    private JsValue CallListener(JsValue function, JsValue thisValue, JsValue[] arguments)
    {
        var outermost = _depth == 0;
        var started = Entered(null, out var previousUrl);
        _depth++;
        try
        {
            if (!outermost)
            {
                return _engine.Call(function, thisValue, arguments);
            }

            _engine.Constraints.Reset();
            var result = _engine.Invoke(function, thisValue, arguments);
            RunPromiseJobs(_engine);
            return result;
        }
        catch (Exception exception) when ((outermost || exception is JavaScriptException) && ToError(exception, _documentUrl) is { } error)
        {
            _host.ReportError(error);
            return JsValue.Undefined;
        }
        finally
        {
            _depth--;
            Left(started, previousUrl);
        }
    }

    private static readonly Prepared<global::Acornima.Ast.Script> PromiseJobsScript = Engine.PrepareScript("void 0", "about:promise-jobs");

    /// <summary>
    /// Runs the queued promise jobs (Jint's event loop). Not with <c>Advanced.ProcessTasks()</c>: outside a running script it
    /// runs them without an execution context, and a resumed async function that then calls a function with a default
    /// parameter naming a binding (<c>init = EMPTY</c>, as the network bindings do) fails with a NullReferenceException
    /// inside Jint (#1199). An empty script runs the same jobs at its end, inside its own context.
    /// </summary>
    internal static void RunPromiseJobs(Engine engine) => engine.Execute(PromiseJobsScript);

    public void DefineGlobal(string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        _engine.SetValue(name, ToJs(value, name));
    }

    public void Dispose()
    {
        // The page's WebGPU devices go with its realm (#1219).
        _disposed = true;
        _gpu?.Dispose();
        _wasm?.Dispose();
        // Its open IndexedDB transactions end with it (#1565): a backend shared by several processes holds a turn for them.
        _indexedDb?.AbortOpenTransactions();
        FailPendingPromises();
        _handles.Clear();
        _engine.Dispose();
    }

    private void DefineStandardGlobals()
    {
        var global = _engine.Global;
        if (!_isWorker)
        {
            _engine.SetValue("window", global);
        }

        _engine.SetValue("self", global);

        var console = new JsObject(_engine);
        foreach (var (name, level) in new[]
                 {
                     ("log", ScriptConsoleLevel.Log), ("info", ScriptConsoleLevel.Info), ("warn", ScriptConsoleLevel.Warn),
                     ("error", ScriptConsoleLevel.Error), ("debug", ScriptConsoleLevel.Debug),
                 })
        {
            console.FastSetProperty(name, Method(name, (_, args) =>
            {
                var (url, line) = CallerPosition();
                _host.Console(level, Format(args), url, line);
                return JsValue.Undefined;
            }));
        }

        // console.assert (Console Standard, #1614; Speedometer's runner asserts before it reads its result): nothing for a true
        // condition, otherwise an error line "Assertion failed" with the rest of the arguments.
        console.FastSetProperty("assert", Method("assert", (_, args) =>
        {
            if (args.Length == 0 || !TypeConverter.ToBoolean(args[0]))
            {
                var (url, line) = CallerPosition();
                _host.Console(ScriptConsoleLevel.Error, args.Length > 1 ? "Assertion failed: " + Format(args[1..]) : "Assertion failed", url, line);
            }

            return JsValue.Undefined;
        }));

        _engine.SetValue("console", console);

        _engine.SetValue("setTimeout", Function("setTimeout", (_, args) => SetTimer(args, repeat: false)));
        _engine.SetValue("setInterval", Function("setInterval", (_, args) => SetTimer(args, repeat: true)));
        _engine.SetValue("clearTimeout", Function("clearTimeout", (_, args) => ClearTimer(args)));
        _engine.SetValue("clearInterval", Function("clearInterval", (_, args) => ClearTimer(args)));
        _engine.SetValue("queueMicrotask", Function("queueMicrotask", (_, args) =>
        {
            var callback = args.Length > 0 ? args[0] : JsValue.Undefined;
            if (callback is not global::Jint.Native.Function.Function)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError,
                    "Failed to execute 'queueMicrotask': parameter 1 is not of type 'Function'.");
            }

            QueueMicrotask(callback);
            return JsValue.Undefined;
        }));

        // atob and btoa (HTML, forgiving base64) on strings of Latin-1 characters. The .NET loader of a Blazor app decodes
        // its WebAssembly feature probe with atob.
        _engine.SetValue("btoa", Function("btoa", (_, args) =>
        {
            var text = TypeConverter.ToString(args.Length > 0 ? args[0] : JsValue.Undefined);
            var bytes = new byte[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] > 0xFF)
                {
                    throw InvalidCharacter("Failed to execute 'btoa': The string to be encoded contains characters outside of the Latin1 range.");
                }

                bytes[i] = (byte)text[i];
            }

            return Convert.ToBase64String(bytes);
        }));
        _engine.SetValue("atob", Function("atob", (_, args) =>
        {
            var text = TypeConverter.ToString(args.Length > 0 ? args[0] : JsValue.Undefined)
                .Replace(" ", "").Replace("\t", "").Replace("\n", "").Replace("\f", "").Replace("\r", "");
            if (text.Length % 4 == 0)
            {
                text = text.EndsWith("==", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('=') ? text[..^1] : text;
            }

            if (text.Length % 4 == 1 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/'))
            {
                throw InvalidCharacter("Failed to execute 'atob': The string to be decoded is not correctly encoded.");
            }

            var bytes = Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));
            return string.Create(bytes.Length, bytes, (chars, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                {
                    chars[i] = (char)source[i];
                }
            });
        }));

        var location = new JsObject(_engine);
        location.DefineOwnProperty("href", new PropertyDescriptor(_documentUrl, writable: false, enumerable: true, configurable: false));
        location.FastSetProperty("toString", Method("toString", (_, _) => _documentUrl));
        _engine.SetValue("location", location);
    }

    /// <summary>
    /// An exception of a callback the realm calls itself (a mutation observer's) that must not stop the others: reported
    /// to the console as an uncaught error, the way the host reports one of a script or callback.
    /// </summary>
    private void ReportUncaught(JavaScriptException exception)
    {
        if (ToError(exception, _documentUrl) is { } error)
        {
            _host.ReportError(error);
        }
    }

    /// <summary>An InvalidCharacterError DOMException of atob and btoa; a plain Error in a realm without DOMException.</summary>
    private JavaScriptException InvalidCharacter(string message) =>
        _engine.GetValue("DOMException") is global::Jint.Native.Function.Function constructor
            ? new JavaScriptException(_engine.Construct(constructor, message, "InvalidCharacterError"))
            : new JavaScriptException(_engine.Intrinsics.Error, message);

    /// <summary>Hands a function to the host as a microtask; returns its number (counted up from 1 per realm, in queue order).</summary>
    private long QueueMicrotask(JsValue function)
    {
        var callback = new JintCallback(function, [], null) { Microtask = ++_lastMicrotask, ScriptUrl = RunningScriptUrl };
        _host.QueueMicrotask(callback);
        return callback.Microtask;
    }

    private JsValue SetTimer(JsValue[] args, bool repeat)
    {
        var handler = args.Length > 0 ? args[0] : JsValue.Undefined;
        var delay = args.Length > 1 ? TypeConverter.ToNumber(args[1]) : 0;
        if (double.IsNaN(delay) || delay < 0)
        {
            delay = 0;
        }

        // A string handler is evaluated as code when the timer fires (legacy form); extra arguments go to a function.
        var callback = handler is global::Jint.Native.Function.Function or global::Jint.Native.Function.BindFunction
            ? new JintCallback(handler, args.Length > 2 ? args[2..] : [], null) { ScriptUrl = RunningScriptUrl }
            : new JintCallback(JsValue.Undefined, [], TypeConverter.ToString(handler)) { ScriptUrl = RunningScriptUrl };
        return _host.SetTimer(callback, delay, repeat);
    }

    private JsValue ClearTimer(JsValue[] args)
    {
        if (args.Length > 0)
        {
            var id = TypeConverter.ToNumber(args[0]);
            if (id is > 0 and <= int.MaxValue)
            {
                _host.ClearTimer((int)id);
            }
        }

        return JsValue.Undefined;
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, body);

    /// <summary>
    /// <c>alert</c>, <c>confirm</c>, <c>prompt</c> and <c>print</c> of a window (#1271; not in workers). The host blocks until the
    /// person answered; the time the dialog was open does not count against the script's time limit.
    /// </summary>
    private void DefineDialogs()
    {
        JsValue Show(ScriptDialogKind kind, JsValue[] args)
        {
            // alert() without an argument shows an empty message; prompt's default is "" unless given.
            var message = args.Length > 0 && !args[0].IsUndefined() ? TypeConverter.ToString(args[0]) : string.Empty;
            var defaultText = kind == ScriptDialogKind.Prompt
                ? args.Length > 1 && !args[1].IsUndefined() ? TypeConverter.ToString(args[1]) : string.Empty
                : null;
            var answer = _host.ShowDialog(kind, message, defaultText);
            // The script's time limit (ScriptTimeLimit) starts again after the dialog.
            _engine.Constraints.Reset();
            return kind switch
            {
                ScriptDialogKind.Alert => JsValue.Undefined,
                ScriptDialogKind.Confirm => answer.Accepted,
                _ => answer.Accepted ? answer.Text ?? string.Empty : JsValue.Null,
            };
        }

        _engine.SetValue("alert", Function("alert", (_, args) => Show(ScriptDialogKind.Alert, args)));
        _engine.SetValue("confirm", Function("confirm", (_, args) => Show(ScriptDialogKind.Confirm, args)));
        _engine.SetValue("prompt", Function("prompt", (_, args) => Show(ScriptDialogKind.Prompt, args)));
        // print() asks the host (#1301), which prints with beforeprint and afterprint around it; the script goes on at once.
        _engine.SetValue("print", Function("print", (_, _) =>
        {
            _host.Print();
            return JsValue.Undefined;
        }));
    }

    private PropertyDescriptor Method(string name, Func<JsValue, JsValue[], JsValue> body) =>
        new(new ClrFunction(_engine, name, body), writable: true, enumerable: true, configurable: true);

    /// <summary>The script position of the running host call: the innermost script frame of a page script.</summary>
    private (string Url, int Line) CallerPosition()
    {
        var (url, line, _) = CallerLocation();
        return (url, line);
    }

    /// <summary>The capture API's maker of a MediaStream around a host track's JSON (a MediaStreamAudioDestinationNode's stream, #1511).</summary>
    internal JsValue? MediaStreamOf { get; set; }

    /// <summary>
    /// The script position of the running host call with its column: the innermost script frame of a page script; the
    /// document's URL and line 0 when no page script is on the stack.
    /// </summary>
    internal (string Url, int Line, int Column) CallerLocation()
    {
        // Jint's stack text has one frame per line, innermost first: "   at name (url:line:column)".
        foreach (var frame in _engine.Advanced.StackTrace.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = FramePosition().Match(frame.Trim());
            if (match.Success && match.Groups["url"].Value is not (DomBindings.SourceUrl or NetworkBindings.SourceUrl or MessagingBindings.SourceUrl
                or CanvasBindings.SourceUrl or GpuBindings.SourceUrl or WebGlBindings.SourceUrl or StorageBindings.SourceUrl
                or MediaBindings.SourceUrl or WebAudioBindings.SourceUrl or MediaCaptureBindings.SourceUrl or WebCodecsBindings.SourceUrl or AnimationBindings.SourceUrl or StreamsBindings.SourceUrl or CryptoBindings.SourceUrl or WasmBindings.SourceUrl or PerformanceBindings.SourceUrl))
            {
                return (DisplayUrl(match.Groups["url"].Value), int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture));
            }
        }

        return (_documentUrl, 0, 0);
    }

    /// <summary>
    /// <c>reportError(e)</c> (#1402) whose error event nobody canceled: the console error of an uncaught exception, through the
    /// host's <see cref="IScriptHost.ReportError"/> as for an exception of a callback (in a worker it also reaches the Worker).
    /// </summary>
    internal void ReportException(JsValue value, string message, string url, int line, int column)
    {
        var name = ErrorName(value);
        var stack = value is ObjectInstance error && error.Get("stack") is JsString text ? text.ToString() : null;
        _host.ReportError(new ScriptError(name == "SyntaxError" ? ScriptErrorKind.Syntax : ScriptErrorKind.Runtime, message, stack, url, line,
            column) { Name = name });
    }

    /// <summary>The console arguments as one line: strings as they are, objects as JSON where possible, joined by spaces.</summary>
    private string Format(JsValue[] args)
    {
        var text = new StringBuilder();
        foreach (var arg in args)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(Display(arg));
        }

        return text.ToString();
    }

    private string Display(JsValue value)
    {
        if (value is ObjectInstance obj && value is not global::Jint.Native.Function.Function)
        {
            if (obj.HasProperty("stack") && obj.Get("stack") is JsString stack)
            {
                return stack.ToString();
            }

            try
            {
                var json = new JsonSerializer(_engine).Serialize(value);
                if (json.IsString())
                {
                    return json.ToString();
                }
            }
            catch (JavaScriptException)
            {
                // Cyclic or otherwise not serializable: fall back to the string conversion.
            }
        }

        try
        {
            return TypeConverter.ToString(value);
        }
        catch (JavaScriptException)
        {
            return value.ToString();
        }
    }

    private JsValue ToJs(object? value, string name) => value switch
    {
        null => JsValue.Null,
        bool b => b ? JsBoolean.True : JsBoolean.False,
        int i => JsNumber.Create(i),
        double d => JsNumber.Create(d),
        string s => new JsString(s),
        ScriptFunction function => Function(name, (_, args) => ToJs(function(args.Select(FromJs).ToArray()), name)),
        _ => throw new ArgumentException($"A global of type {value.GetType()} is not supported.", nameof(value)),
    };

    private object? FromJs(JsValue value)
    {
        if (value.IsNull() || value.IsUndefined())
        {
            return null;
        }

        if (value.IsBoolean())
        {
            return value.AsBoolean();
        }

        if (value.IsNumber())
        {
            return value.AsNumber();
        }

        if (value.IsString())
        {
            return value.AsString();
        }

        return value is global::Jint.Native.Function.Function ? new JintCallback(value, [], null) { ScriptUrl = RunningScriptUrl } : Display(value);
    }

    /// <summary>The URL to show for a script position: an inline module script's key becomes its document's URL.</summary>
    private string DisplayUrl(string location) => _inlineUrls.TryGetValue(location, out var url) ? url : location;

    /// <summary>The <c>import.meta.url</c> of a module: its base URL (the response URL after a redirect, the document's for an inline module).</summary>
    private string ImportMetaUrl(string location) => _baseUrls.TryGetValue(location, out var baseUrl) ? baseUrl : DisplayUrl(location);

    /// <summary>
    /// The constructor name of a thrown value: its <c>name</c>, or for an error class without its own name property (as
    /// test262's Test262Error) its constructor's name; null for a value that is no object.
    /// </summary>
    private static string? ErrorName(JsValue thrown)
    {
        if (thrown is not ObjectInstance error)
        {
            return null;
        }

        if (error.Get("name") is JsString name)
        {
            return name.ToString();
        }

        return error.Get("constructor") is ObjectInstance constructor && constructor.Get("name") is JsString constructorName
            && constructorName.ToString().Length > 0
            ? constructorName.ToString()
            : null;
    }

    private ScriptError? ToError(Exception exception, string url)
    {
        switch (exception)
        {
            case ScriptPreparationException { InnerException: { } inner }:
                return ToError(inner, url);

            case ScriptPreparationException preparation:
                // Jint refuses to prepare code that parsed, e.g. nested deeper than its hoisting allows (256 levels since Jint
                // 4.7; reCAPTCHA's recaptcha__en.js, #1453). Unmapped, it ended the script element's task with no console line
                // and no load event. The script did not run; the error is reported as V8 reports nesting too deep: a RangeError.
                return new ScriptError(ScriptErrorKind.Runtime, $"RangeError: {preparation.Message}", null, url, 0, 0) { Name = "RangeError" };

            case ParseErrorException parse:
                return new ScriptError(ScriptErrorKind.Syntax, $"SyntaxError: {parse.Description}", null, url, parse.LineNumber,
                    parse.Column) { Name = "SyntaxError" };

            case JavaScriptException script:
            {
                var location = script.Location;
                var name = script.Error is ObjectInstance error && error.Get("name") is JsString errorName ? errorName.ToString() : null;
                var message = name is null ? script.Message : $"{name}: {script.Message}";
                var kind = name == "SyntaxError" ? ScriptErrorKind.Syntax : ScriptErrorKind.Runtime;
                var file = string.IsNullOrEmpty(location.SourceFile) ? url : DisplayUrl(location.SourceFile);
                return new ScriptError(kind, message, script.JavaScriptStackTrace, file, location.Start.Line,
                    location.Start.Line > 0 ? location.Start.Column + 1 : 0) { Name = ErrorName(script.Error) };
            }

            case PromiseRejectedException rejected:
                // A module whose top-level await rejected.
                return new ScriptError(ScriptErrorKind.Runtime, rejected.Message, null, url, 0, 0) { Name = ErrorName(rejected.RejectedValue) };

            case ExecutionCanceledException:
                return new ScriptError(ScriptErrorKind.Limit, "The script was terminated.", null, url, 0, 0);

            case WasmTimeoutException:
                return new ScriptError(ScriptErrorKind.Limit, "The WebAssembly code ran longer than the time limit and was stopped.", null, url, 0, 0);

            case TimeoutException:
                return new ScriptError(ScriptErrorKind.Limit, "The script ran longer than the time limit and was stopped.", null, url, 0, 0);

            case StatementsCountOverflowException:
                return new ScriptError(ScriptErrorKind.Limit, "The script ran more statements than allowed and was stopped.", null, url, 0, 0);

            case MemoryLimitExceededException:
                return new ScriptError(ScriptErrorKind.Limit, "The script used more memory than allowed and was stopped.", null, url, 0, 0);

            case RecursionDepthOverflowException recursion:
                return new ScriptError(ScriptErrorKind.Limit,
                    $"RangeError: Maximum call stack size exceeded ({recursion.CallChain}).", null, url, 0, 0) { Name = "RangeError" };

            default:
                return null;
        }
    }

    [GeneratedRegex(@"^at (?:.* \()?(?<url>.*):(?<line>\d+):(?<column>\d+)\)?$")]
    private static partial Regex FramePosition();

    /// <summary>
    /// Resolves module specifiers and fetches module scripts through the host. The module script <see cref="EvaluateModule"/>
    /// runs comes from its text instead; JSON and CSS modules (import attributes) are not supported. A module is keyed by
    /// its requested URL; its relative imports resolve against its base URL (the response URL after a redirect).
    /// </summary>
    private sealed class HostModuleLoader(JintRealm realm) : IModuleLoader
    {
        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
        {
            var specifier = moduleRequest.Specifier;
            if (referencingModuleLocation is null && realm._entryTexts.ContainsKey(specifier))
            {
                return new ResolvedSpecifier(moduleRequest, specifier, null, SpecifierType.RelativeOrAbsolute);
            }

            if (moduleRequest.Attributes is { Length: > 0 })
            {
                throw new JavaScriptException(realm._engine.Intrinsics.TypeError,
                    $"Failed to load the module \"{specifier}\": JSON and CSS modules are not supported.");
            }

            var referrer = string.IsNullOrEmpty(referencingModuleLocation) ? realm._documentUrl
                : realm._baseUrls.TryGetValue(referencingModuleLocation, out var baseUrl) ? baseUrl
                : realm.DisplayUrl(referencingModuleLocation);
            var url = realm._host.ResolveModule(specifier, referrer)
                ?? throw new JavaScriptException(realm._engine.Intrinsics.TypeError,
                    $"Failed to resolve module specifier \"{specifier}\" from {referrer}.");
            return new ResolvedSpecifier(moduleRequest, url, null, SpecifierType.RelativeOrAbsolute);
        }

        public Module LoadModule(Engine engine, ResolvedSpecifier resolved)
        {
            if (realm._entryTexts.TryGetValue(resolved.Key, out var entry))
            {
                realm._debugger?.ParsedModule(resolved.Key, realm.DisplayUrl(resolved.Key), entry);
                return FunctionSourceText.BuildModule(engine, resolved, BigIntAssignmentRewriter.RewriteForJint(entry, module: true));
            }

            var loaded = realm._host.LoadModule(resolved.Key)
                ?? throw new JavaScriptException(engine.Intrinsics.TypeError, $"Failed to fetch the module script {resolved.Key}.");
            if (loaded.BaseUrl is { } baseUrl && baseUrl != resolved.Key)
            {
                realm._baseUrls[resolved.Key] = baseUrl;
            }

            realm._debugger?.ParsedModule(resolved.Key, loaded.Url, loaded.Text);
            return FunctionSourceText.BuildModule(engine, resolved, BigIntAssignmentRewriter.RewriteForJint(loaded.Text, module: true));
        }
    }

    /// <summary>A script function (with its extra timer arguments) or, for a string timer handler, the code to evaluate.</summary>
    internal sealed class JintCallback(JsValue function, JsValue[] arguments, string? code) : ScriptCallback
    {
        public JsValue Function { get; } = function;

        public JsValue[] Arguments { get; } = arguments;

        public string? Code { get; } = code;

        /// <summary>The number of a callback queued as a microtask; 0 for a timer or any other callback.</summary>
        public long Microtask { get; init; }

        /// <summary>A callback of the realm's own bindings (a port's messages, a worker's errors), called with the host's arguments.</summary>
        public Action<IReadOnlyList<object?>>? Native { get; init; }

        /// <summary>The URL of the script that was running when the callback was handed over; null if unknown.</summary>
        public string? ScriptUrl { get; init; }
    }
}
