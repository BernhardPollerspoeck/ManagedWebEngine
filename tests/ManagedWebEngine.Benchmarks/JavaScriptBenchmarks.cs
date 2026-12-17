using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Conformance.Test262;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The own JavaScript engine Script.IL (#1391) against Jint: the same scripts on both, through the script contract. Each
/// workload is a function the script hands to the host once (so parsing and compiling stay out of the measurement);
/// the benchmark calls it with <see cref="IScriptRealm.Invoke"/>.
/// </summary>
[MemoryDiagnoser]
public class JavaScriptBenchmarks
{
    private static readonly Dictionary<string, string> Workloads = new(StringComparer.Ordinal)
    {
        ["fib(20)"] = "function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } keep(function () { return fib(20); });",
        ["property loop"] = """
            var points = [];
            for (var i = 0; i < 100; i++) { points.push({ x: i, y: i * 2, z: 0 }); }
            keep(function () {
              for (var round = 0; round < 100; round++) {
                for (var j = 0; j < points.length; j++) { var p = points[j]; p.z = p.x + p.y + p.z; }
              }
              return points[99].z;
            });
            """,
        ["array sum"] = """
            var numbers = [];
            for (var i = 0; i < 10000; i++) { numbers.push(i); }
            keep(function () { var sum = 0; for (var k = 0; k < numbers.length; k++) { sum += numbers[k]; } return sum; });
            """,
        ["string concat"] = "keep(function () { var s = ''; for (var i = 0; i < 2000; i++) { s += 'ab' + i; } return s.length; });",
        // A typical tokenizer regex (#1412): identifiers, numbers, strings, comments and punctuators over 100 KB of source.
        ["regex tokenizer"] = """
            var unit = "function add(a, b) { return a + b * 42.5; } // sum\nvar name = 'tokenizer', list = [1, 2, 3];\n";
            var source = '';
            while (source.length < 100000) { source += unit; }
            var token = /\s+|\/\/[^\n]*|[A-Za-z_$][\w$]*|\d+(?:\.\d+)?|'(?:[^'\\]|\\.)*'|[{}()[\];,.=+*\/-]/g;
            keep(function () {
              var count = 0, m;
              token.lastIndex = 0;
              while ((m = token.exec(source)) !== null) { count++; }
              return count;
            });
            """,
    };

    private IScriptRealm _jint = null!;
    private IScriptRealm _own = null!;
    private ScriptCallback _jintWorkload = null!;
    private ScriptCallback _ownWorkload = null!;

    [Params("fib(20)", "property loop", "array sum", "string concat", "regex tokenizer")]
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
        // The tokenizer without the memory limit: Jint counts the thread's allocations, which its 100 KB of matches exceed (#1412).
        var limits = Workload == "regex tokenizer"
            ? new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000, MaxMemoryBytes = null }
            : new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000 };
        var realm = engine.CreateRealm(new ScriptRealmOptions("about:blank", new RunnerHost()) { Limits = limits });
        ScriptCallback? workload = null;
        realm.DefineGlobal("keep", new ScriptFunction(arguments =>
        {
            workload = arguments[0] as ScriptCallback;
            return null;
        }));
        var result = realm.Evaluate(new ScriptSource(Workloads[Workload], "benchmark.js"));
        if (result.Error is { } error || workload is null)
        {
            throw new InvalidOperationException($"The workload {Workload} does not run: {result.Error?.Message}");
        }

        // A first call checks the workload and lets each engine compile what it compiles lazily.
        if (realm.Invoke(workload).Error is { } first)
        {
            throw new InvalidOperationException($"The workload {Workload} fails: {first.Message}");
        }

        return (realm, workload);
    }
}
