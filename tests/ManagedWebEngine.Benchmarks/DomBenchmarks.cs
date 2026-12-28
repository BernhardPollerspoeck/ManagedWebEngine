using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Conformance.Test262;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// DOM accesses from script (#1474): the same workloads on Jint's and the own engine's DOM bindings, each realm over a
/// document of its own, through the script contract as in <see cref="JavaScriptBenchmarks"/>.
/// </summary>
[MemoryDiagnoser]
public class DomBenchmarks
{
    private static readonly Dictionary<string, string> Workloads = new(StringComparer.Ordinal)
    {
        // Build 200 elements with a text child each, then take them out again.
        ["build tree"] = """
            keep(function () {
              var body = document.body;
              for (var i = 0; i < 200; i++) { var div = document.createElement('div'); div.appendChild(document.createTextNode('x' + i)); body.appendChild(div); }
              while (body.firstChild) { body.removeChild(body.firstChild); }
            });
            """,
        // Walk 200 children by the sibling attributes and read their node names.
        ["walk siblings"] = """
            for (var i = 0; i < 200; i++) { document.body.appendChild(document.createElement(i % 2 ? 'span' : 'p')); }
            keep(function () { var n = 0; for (var c = document.body.firstChild; c; c = c.nextSibling) { n += c.nodeName.length; } return n; });
            """,
        // Read and write attributes and a reflected one.
        ["attributes"] = """
            var a = document.createElement('a');
            keep(function () {
              for (var i = 0; i < 500; i++) { a.setAttribute('title', 't' + i); a.id = a.getAttribute('title'); a.hidden = !a.hidden; }
              return a.id;
            });
            """,
        // Index a live NodeList and toggle a class.
        ["lists and classList"] = """
            for (var i = 0; i < 100; i++) { document.body.appendChild(document.createElement('li')); }
            keep(function () {
              var list = document.body.childNodes, n = 0;
              for (var i = 0; i < list.length; i++) { list[i].classList.toggle('on'); n += list[i].classList.length; }
              return n;
            });
            """,
    };

    private IScriptRealm _jint = null!;
    private IScriptRealm _own = null!;
    private ScriptCallback _jintWorkload = null!;
    private ScriptCallback _ownWorkload = null!;

    [Params("build tree", "walk siblings", "attributes", "lists and classList")]
    public string Workload { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        (_jint, _jintWorkload) = Prepare(new JintScriptEngine());
        (_own, _ownWorkload) = Prepare(new ILScriptEngine());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _jint.Dispose();
        _own.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Jint")]
    public ScriptResult Jint() => _jint.Invoke(_jintWorkload);

    [Benchmark(Description = "Own engine (Script.IL)")]
    public ScriptResult Own() => _own.Invoke(_ownWorkload);

    private (IScriptRealm Realm, ScriptCallback Workload) Prepare(IScriptEngine engine)
    {
        var url = Url.TryParse("https://bench.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new Document(url);
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var realm = engine.CreateRealm(new ScriptRealmOptions(url.Href, new RunnerHost())
        {
            Document = document,
            Limits = new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000 },
        });
        ScriptCallback? workload = null;
        realm.DefineGlobal("keep", new ScriptFunction(arguments =>
        {
            workload = arguments[0] as ScriptCallback;
            return null;
        }));
        var result = realm.Evaluate(new ScriptSource(Workloads[Workload], "dom-benchmark.js"));
        if (result.Error is not null || workload is null)
        {
            throw new InvalidOperationException($"The workload {Workload} does not run: {result.Error?.Message}");
        }

        if (realm.Invoke(workload).Error is { } first)
        {
            throw new InvalidOperationException($"The workload {Workload} fails: {first.Message}");
        }

        return (realm, workload);
    }
}
