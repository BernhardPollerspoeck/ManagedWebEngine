using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The own JavaScript parser (#1390) against Acornima, the parser Jint uses (it comes with Jint, in this project only):
/// time and allocations of a full parse of large real bundles, the built Speedometer workloads.
/// </summary>
[MemoryDiagnoser]
public class ParserBenchmarks
{
    private string _source = string.Empty;
    private bool _module;

    [Params(
        "editors/dist/assets/codemirror-521de7ab.js",
        "newssite/news-nuxt/dist/_nuxt/entry.30f4d106.js",
        "react-stockcharts/build/static/js/2.8e539c84.chunk.js")]
    public string Bundle { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _source = File.ReadAllText(Path.Combine(Pages.RepositoryRoot(), "tests", "data", "speedometer", "resources", Bundle));
        // A bundle with import/export statements is a module, the others are classic scripts.
        _module = JavaScriptParser.ParseScript(_source).Error is not null;
        var own = OwnParser();
        if (own.Error is not null)
        {
            throw new InvalidOperationException($"The own parser rejects {Bundle}: {own.Error}");
        }
    }

    [Benchmark(Description = "Own parser (Script.Parser)")]
    public ParseResult OwnParser() => _module
        ? JavaScriptParser.ParseModule(_source)
        : JavaScriptParser.ParseScript(_source);

    [Benchmark(Baseline = true, Description = "Acornima (Jint's parser)")]
    public object Acornima() => _module
        ? new global::Acornima.Parser().ParseModule(_source)
        : new global::Acornima.Parser().ParseScript(_source);
}
