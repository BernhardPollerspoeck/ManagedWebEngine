using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Conformance.Test262;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The set-up of a realm per engine (#1613): a window realm over a small document, with the DOM and web API bindings every page
/// gets, created and disposed again, as each navigation and each frame does.
/// </summary>
[MemoryDiagnoser]
public class RealmBenchmarks
{
    private readonly JintScriptEngine _jint = new();
    private readonly ILScriptEngine _own = new();
    private Document _document = null!;
    private Url _url = null!;

    [GlobalSetup]
    public void Setup()
    {
        _url = Url.TryParse("https://bench.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        _document = new Document(_url);
        var html = _document.AppendChild(_document.CreateElement("html"));
        html.AppendChild(_document.CreateElement("head"));
        html.AppendChild(_document.CreateElement("body"));
    }

    [Benchmark(Baseline = true, Description = "Jint")]
    public void Jint() => Create(_jint);

    [Benchmark(Description = "Own engine (Script.IL)")]
    public void Own() => Create(_own);

    private void Create(IScriptEngine engine)
    {
        using var realm = engine.CreateRealm(new ScriptRealmOptions(_url.Href, new RunnerHost())
        {
            Document = _document,
            Limits = new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000 },
        });
        // One evaluation, so an engine that sets its globals up lazily pays for them too.
        if (realm.Evaluate(new ScriptSource("document.body.nodeName", "realm-benchmark.js")).Error is { } error)
        {
            throw new InvalidOperationException($"The realm does not run: {error.Message}");
        }
    }
}
