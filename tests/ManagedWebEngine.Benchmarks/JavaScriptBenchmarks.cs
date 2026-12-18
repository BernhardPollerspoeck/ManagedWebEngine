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
        // 10 000 sequential awaits (#1411): each resumes from a promise job; the run includes draining the host's jobs.
        ["10000 awaits"] = """
            var total = 0;
            keep(function () { (async function () { for (let i = 0; i < 10000; i++) { total += await i; } })(); });
            """,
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
        // Iterating a generator of 100 000 values (#1414): each next() resumes the generator's state machine.
        ["generator 100000"] = """
            function* values(n) { for (let i = 0; i < n; i++) yield i; }
            keep(function () { var sum = 0; for (const v of values(100000)) { sum += v; } return sum; });
            """,
        // A property site that sees four shapes (#1419): polymorphic inline caches.
        ["polymorphic site"] = """
            var shapes = [];
            for (var i = 0; i < 100; i++) {
              var r = i % 4;
              shapes.push(r === 0 ? { v: i } : r === 1 ? { a: 0, v: i } : r === 2 ? { a: 0, b: 0, v: i } : { a: 0, b: 0, c: 0, v: i });
            }
            keep(function () {
              var sum = 0;
              for (var round = 0; round < 100; round++) { for (var j = 0; j < shapes.length; j++) { sum += shapes[j].v; } }
              return sum;
            });
            """,
        // A property site that sees twenty shapes (#1419): megamorphic, the lookup without a cache. The shapes come from named
        // adds (a computed key would put the objects in dictionary mode): one subset of a to e per shape, then v.
        ["megamorphic site"] = """
            function make(n, v) {
              var o = {};
              if (n & 1) { o.a = 0; } if (n & 2) { o.b = 0; } if (n & 4) { o.c = 0; } if (n & 8) { o.d = 0; } if (n & 16) { o.e = 0; }
              o.v = v;
              return o;
            }
            var many = [];
            for (var i = 0; i < 100; i++) { many.push(make(i % 20, i)); }
            keep(function () {
              var sum = 0;
              for (var round = 0; round < 100; round++) { for (var j = 0; j < many.length; j++) { sum += many[j].v; } }
              return sum;
            });
            """,
        // Object creation in a loop (#1419): every object of one literal shares its shapes.
        ["object creation"] = """
            keep(function () {
              var last;
              for (var i = 0; i < 10000; i++) { last = { x: i, y: i + 1, z: i + 2 }; }
              return last.x + last.y + last.z;
            });
            """,
        // String building by += and by join (#1419).
        ["string +="] = "keep(function () { var s = ''; for (var i = 0; i < 20000; i++) { s += 'item ' + i + ', '; } return s.length; });",
        ["string join"] = "keep(function () { var parts = []; for (var i = 0; i < 20000; i++) { parts.push('item ' + i); } return parts.join(', ').length; });",
    };

    private IScriptRealm _jint = null!;
    private IScriptRealm _own = null!;
    private ScriptCallback _jintWorkload = null!;
    private ScriptCallback _ownWorkload = null!;
    private RunnerHost _jintHost = null!;
    private RunnerHost _ownHost = null!;

    [Params("fib(20)", "property loop", "array sum", "string concat", "10000 awaits", "regex tokenizer", "generator 100000", "polymorphic site",
        "megamorphic site", "object creation", "string +=", "string join")]
    public string Workload { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        (_jint, _jintWorkload, _jintHost) = Prepare(new JintScriptEngine());
        (_own, _ownWorkload, _ownHost) = Prepare(new ILScriptEngine());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _jint.Dispose();
        _own.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Jint")]
    public ScriptResult Jint() => Run(_jint, _jintWorkload, _jintHost);

    [Benchmark(Description = "Own engine (Script.IL)")]
    public ScriptResult Own() => Run(_own, _ownWorkload, _ownHost);

    /// <summary>Calls the workload, then runs the jobs it queued on the host (the own engine's promise jobs; Jint runs its own).</summary>
    private static ScriptResult Run(IScriptRealm realm, ScriptCallback workload, RunnerHost host)
    {
        var result = realm.Invoke(workload);
        while (host.Next() is { } job)
        {
            realm.Invoke(job);
        }

        return result;
    }

    private (IScriptRealm Realm, ScriptCallback Workload, RunnerHost Host) Prepare(IScriptEngine engine)
    {
        // The tokenizer without the memory limit: Jint counts the thread's allocations, which its 100 KB of matches exceed (#1412).
        var limits = Workload == "regex tokenizer"
            ? new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000, MaxMemoryBytes = null }
            : new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000 };
        var host = new RunnerHost();
        var realm = engine.CreateRealm(new ScriptRealmOptions("about:blank", host) { Limits = limits });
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
        if (Run(realm, workload, host).Error is { } first)
        {
            throw new InvalidOperationException($"The workload {Workload} fails: {first.Message}");
        }

        return (realm, workload, host);
    }
}
