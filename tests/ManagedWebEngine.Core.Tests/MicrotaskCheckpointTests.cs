using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The microtask checkpoint's time limit (#1571): a queue that keeps refilling is cut off after the script time limit, but the
/// time WebAssembly code ran inside the microtasks does not count, as for the realm's own limit (#1258). The realm here is
/// Jint's behind a wrapper that reports a WebAssembly time of an hour for every call, so no real WebAssembly and no clock is
/// needed: the checkpoint's limit is one tick, which every microtask runs past.
/// </summary>
public sealed class MicrotaskCheckpointTests
{
    // queueMicrotask, not promises: Jint runs its promise jobs itself, the host queues only the callbacks of queueMicrotask.
    private const string Chain = """
        window.n = 0;
        function step() { if (++window.n < 50) queueMicrotask(step); }
        queueMicrotask(step);
        """;

    [Fact]
    public void A_refilling_queue_is_cut_off_after_the_time_limit()
    {
        var log = Run(Chain, wasmPerCall: TimeSpan.Zero);

        Assert.Contains(log, line => line.Contains("queued microtasks were dropped", StringComparison.Ordinal));
        Assert.NotEqual("50", log[^1]);
    }

    [Fact]
    public void The_time_WebAssembly_ran_inside_the_microtasks_does_not_count_to_the_limit()
    {
        var log = Run(Chain, wasmPerCall: TimeSpan.FromHours(1));

        Assert.DoesNotContain(log, line => line.Contains("queued microtasks were dropped", StringComparison.Ordinal));
        Assert.Equal("50", log[^1]);
    }

    private static List<string> Run(string script, TimeSpan wasmPerCall)
    {
        var url = Url.TryParse("https://checkpoint.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes("<!DOCTYPE html><p>checkpoint</p>"), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var log = new List<string>();
        using var runner = new ScriptRunner(new WasmReportingEngine(new JintScriptEngine(), wasmPerCall), document, new AngleSharpHtmlParser(), cssParser,
            new AngleSharpStyleEngine(cssParser), ScriptLimits.Default with { Timeout = TimeSpan.FromTicks(1) }, (_, text, _, _) => log.Add(text),
            (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        runner.Run(new ScriptSource(script, url.Href));
        runner.Run(new ScriptSource("console.log(String(window.n));", url.Href));
        return log;
    }

    // An engine whose realms report wasmPerCall more WebAssembly time after every call into them. The inner realm has no time
    // limit of its own, so only the checkpoint's limit (the runner's) is under test.
    private sealed class WasmReportingEngine(IScriptEngine inner, TimeSpan wasmPerCall) : IScriptEngine
    {
        public IScriptRealm CreateRealm(ScriptRealmOptions options) =>
            new Realm(inner.CreateRealm(options with { Limits = options.Limits with { Timeout = null } }), wasmPerCall);
    }

    private sealed class Realm(IScriptRealm inner, TimeSpan wasmPerCall) : IScriptRealm
    {
        public TimeSpan WasmTime { get; private set; }

        public ScriptResult Evaluate(ScriptSource source) => inner.Evaluate(source);

        public ScriptResult EvaluateModule(ScriptSource source, bool inline = false) => inner.EvaluateModule(source, inline);

        public ScriptResult Invoke(ScriptCallback callback, IReadOnlyList<object?>? arguments = null)
        {
            var result = inner.Invoke(callback, arguments);
            WasmTime += wasmPerCall;
            return result;
        }

        public void DefineGlobal(string name, object? value) => inner.DefineGlobal(name, value);

        public Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options) => inner.EvaluateValue(expression, options);

        public Task<ScriptEvaluation> CallFunction(string functionDeclaration, ScriptArgument thisValue, IReadOnlyList<ScriptArgument> arguments,
            ScriptValueOptions options) => inner.CallFunction(functionDeclaration, thisValue, arguments, options);

        public IReadOnlyList<ScriptProperty>? GetProperties(string objectId, bool ownProperties, string? objectGroup) =>
            inner.GetProperties(objectId, ownProperties, objectGroup);

        public void ReleaseObject(string objectId) => inner.ReleaseObject(objectId);

        public void ReleaseObjectGroup(string objectGroup) => inner.ReleaseObjectGroup(objectGroup);

        public StructuredData Serialize(ScriptArgument value, IReadOnlyList<ScriptArgument>? transfer = null) => inner.Serialize(value, transfer);

        public ScriptValue Deserialize(StructuredData data, ScriptValueOptions options) => inner.Deserialize(data, options);

        public void Dispose() => inner.Dispose();
    }
}
