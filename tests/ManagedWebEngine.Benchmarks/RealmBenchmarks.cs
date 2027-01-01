using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Conformance.Test262;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The set-up of a Script.IL realm for an empty iframe document (#1623): the engine's intrinsics, the DOM bindings and the
/// binding groups, on an engine that made a realm before (so its binding scripts are compiled and shared, as for every
/// iframe after the first). Secure context, no WebAssembly engine in the host (the test262 runner's host).
/// </summary>
[MemoryDiagnoser]
public class RealmBenchmarks
{
    private readonly ILScriptEngine _engine = new();
    private readonly RunnerHost _host = new();

    [GlobalSetup]
    public void Setup() => CreateRealm().Dispose();

    [Benchmark]
    public void EmptyIframeRealm() => CreateRealm().Dispose();

    private IScriptRealm CreateRealm()
    {
        var document = new Document(Url.TryParse("https://example.test/frame.html", null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html"));
        return _engine.CreateRealm(new ScriptRealmOptions("https://example.test/frame.html", _host) { Document = document, SecureContext = true });
    }
}
