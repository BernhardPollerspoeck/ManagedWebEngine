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

/// <summary>
/// The HTML parse behind DOMParser and innerHTML (#1613), as the engine's script host does it (<c>ScriptRunner</c>): a generated
/// markup of 100 cards with style attributes, parsed as a whole document (DOMParser's parseFromString, ParseHtmlUnsafe) and as a
/// fragment in the context of a div whose children it replaces (innerHTML). Without a script engine: both engines call the
/// same host.
/// </summary>
[MemoryDiagnoser]
public class HtmlFragmentBenchmarks
{
    private readonly Html.AngleSharp.AngleSharpHtmlParser _html = new();
    private string _markup = "";
    private byte[] _document = [];
    private Html.HtmlParseOptions _options;
    private Element _host = null!;

    [Params("DOMParser", "innerHTML")]
    public string Api { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var markup = new System.Text.StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            markup.Append("<div class=\"card\" style=\"--i: ").Append(i).Append("\"><h3>Card ").Append(i).Append("</h3><p>Some <b>text</b> and a <a href=\"/c/")
                .Append(i).Append("\">link</a></p></div>");
        }

        _markup = markup.ToString();
        _document = System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE html><body>" + _markup);
        var url = Url.TryParse("https://bench.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        _options = new Html.HtmlParseOptions(url);
        var document = _html.ParseDocument("<!DOCTYPE html><body><div></div>"u8, _options).Document;
        _host = (Element)document.Body!.FirstChild!;
    }

    [Benchmark]
    public int Parse()
    {
        if (Api == "DOMParser")
        {
            return _html.ParseDocument(_document, _options).Document.Body!.ChildNodes.Count;
        }

        while (_host.FirstChild is { } child)
        {
            _host.RemoveChild(child);
        }

        var nodes = _html.ParseFragment(_markup, _host, _options);
        foreach (var node in nodes)
        {
            _host.AppendChild(node);
        }

        return nodes.Count;
    }
}
