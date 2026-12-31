namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// ES modules (#1416): live bindings, cycles, errors in the graph, top-level await and import(); import defer and the
/// source phase imports (#1586).
/// </summary>
public sealed class ModuleTests
{
    private const string Base = "https://example.test/";
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ModuleTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions(Base + "index.html", _host));

    /// <summary>Evaluates the module at <paramref name="url"/>, then the host's event loop; the result and the console lines.</summary>
    private (ScriptResult Result, string Output) Run(string url)
    {
        var result = _realm.EvaluateModule(new ScriptSource(_host.Modules[Base + url], Base + url));
        _host.RunEventLoop(_realm);
        return (result, string.Join("\n", _host.Lines));
    }

    [Fact]
    public void CycleWithLiveBindings()
    {
        _host.Modules[Base + "main.js"] = """
            import { count, increment, b } from './a.js';
            console.log('main ' + count + ' ' + b);
            increment();
            console.log('main ' + count);
            """;
        _host.Modules[Base + "a.js"] = """
            import { fromB, b } from './b.js';
            export let count = 0;
            export function increment() { count++; }
            export { b };
            console.log('a ' + fromB());
            """;
        _host.Modules[Base + "b.js"] = """
            import { increment, count } from './a.js';
            export const b = 'b';
            export function fromB() { return 'count=' + count; }
            console.log('b ' + typeof increment);
            try { count; } catch (e) { console.log('b ' + e.constructor.name); }
            """;

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("b function\nb ReferenceError\na count=0\nmain 0 b\nmain 1", output);
    }

    [Fact]
    public void ImportErrorInADeepDependencyIsReportedOnce()
    {
        _host.Modules[Base + "main.js"] = "import './a.js'; console.log('main');";
        _host.Modules[Base + "a.js"] = "import './b.js'; console.log('a');";
        _host.Modules[Base + "b.js"] = "import './missing.js'; console.log('b');";
        _host.Modules[Base + "other.js"] = "import './b.js'; console.log('other');";

        var (result, output) = Run("main.js");
        var again = _realm.EvaluateModule(new ScriptSource(_host.Modules[Base + "other.js"], Base + "other.js"));

        Assert.False(result.Succeeded);
        Assert.Contains("missing.js", result.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, output);
        Assert.False(again.Succeeded);
        Assert.Single(_host.LoadedModules, url => url == Base + "missing.js");
        Assert.Equal(_host.LoadedModules.Distinct().Count(), _host.LoadedModules.Count);
    }

    [Fact]
    public void TopLevelAwaitOrdersSiblingModules()
    {
        _host.Modules[Base + "main.js"] = """
            import './slow.js';
            import './sync.js';
            import './fast.js';
            console.log('main');
            """;
        _host.Modules[Base + "slow.js"] = "console.log('slow start'); await null; await null; console.log('slow end');";
        _host.Modules[Base + "sync.js"] = "console.log('sync');";
        _host.Modules[Base + "fast.js"] = "console.log('fast start'); await null; console.log('fast end');";

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("slow start\nsync\nfast start\nfast end\nslow end\nmain", output);
    }

    [Fact]
    public void DynamicImportOfAnEvaluatedModuleGivesTheSameNamespace()
    {
        _host.Modules[Base + "main.js"] = """
            import * as ns from './lib.js';
            import data from './data.json' with { type: 'json' };
            console.log('meta ' + import.meta.url + ' ' + import.meta.resolve('./x.js'));
            console.log('json ' + data.answer);
            const again = await import('./lib.js');
            console.log('same ' + (again === ns) + ' ' + again.value + ' ' + Object.keys(again).join());
            """;
        _host.Modules[Base + "lib.js"] = "console.log('lib evaluated'); export const value = 42; export default 'd';";
        _host.Modules[Base + "data.json"] = """{ "answer": 7 }""";

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal($"lib evaluated\nmeta {Base}main.js {Base}x.js\njson 7\nsame true 42 default,value", output);
        Assert.Single(_host.LoadedModules, url => url == Base + "lib.js");
    }

    [Fact]
    public void DynamicImportFromAClassicScript()
    {
        _host.Modules[Base + "lib.js"] = "export const value = 'from lib';";

        var result = _realm.Evaluate(new ScriptSource("import('./lib.js').then(ns => console.log(ns.value), e => console.log('error ' + e));", Base + "page.js"));
        _host.RunEventLoop(_realm);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("from lib", string.Join("\n", _host.Lines));
    }

    /// <summary>
    /// import() in a function that runs after its script ended (a timer, a promise job, a function of another script's
    /// call) resolves against the URL of the script the function is in, not the document's (#1571; Blazor's
    /// blazor.webassembly.js imports ./dotnet.js so).
    /// </summary>
    [Fact]
    public void DynamicImportFromACallbackResolvesAgainstTheFunctionsScript()
    {
        _host.Modules[Base + "_framework/dotnet.js"] = "export const value = 'framework';";
        _host.Modules[Base + "dotnet.js"] = "export const value = 'document';";

        var first = _realm.Evaluate(new ScriptSource("""
            function start() { return import('./dotnet.js').then(ns => console.log('call ' + ns.value)); }
            setTimeout(() => import('./dotnet.js').then(ns => console.log('timer ' + ns.value)), 0);
            Promise.resolve().then(() => { const later = () => import('./dotnet.js'); return later(); })
                .then(ns => console.log('job ' + ns.value));
            """, Base + "_framework/blazor.js"));
        var second = _realm.Evaluate(new ScriptSource("start(); import('./dotnet.js').then(ns => console.log('page ' + ns.value));", Base + "index.html"));
        _host.RunEventLoop(_realm);

        Assert.True(first.Succeeded, first.Error?.Message);
        Assert.True(second.Succeeded, second.Error?.Message);
        var lines = _host.Lines.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["call framework", "job framework", "page document", "timer framework"], lines);
    }

    [Fact]
    public void DeferredImportEvaluatesOnFirstUseOfAStringKey()
    {
        _host.Modules[Base + "main.js"] = """
            import defer * as ns from './dep.js';
            import * as eager from './other.js';
            console.log('main');
            console.log(ns[Symbol.toStringTag] + ' ' + ns.then + ' ' + (ns === eager));
            console.log('value ' + ns.value);
            console.log(Object.keys(ns).join());
            """;
        _host.Modules[Base + "dep.js"] = "console.log('dep'); export const value = 42; export function then() {}";
        _host.Modules[Base + "other.js"] = "console.log('other');";

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("other\nmain\nDeferred Module undefined false\ndep\nvalue 42\nvalue", output);
    }

    [Fact]
    public void DeferredImportEvaluatesItsAsyncDependenciesAtOnce()
    {
        _host.Modules[Base + "main.js"] = """
            import defer * as ns from './dep.js';
            console.log('main');
            console.log(ns.value);
            """;
        _host.Modules[Base + "dep.js"] = "import { tla } from './tla.js'; console.log('dep'); export const value = tla;";
        _host.Modules[Base + "tla.js"] = "console.log('tla'); await null; export const tla = 'done';";

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("tla\nmain\ndep\ndone", output);
    }

    [Fact]
    public void DeferredNamespaceThrowsWhileItsModuleEvaluates()
    {
        _host.Modules[Base + "main.js"] = """
            import defer * as ns from './dep.js';
            globalThis.ns = ns;
            try { ns.value; } catch (e) { console.log(e.constructor.name); }
            """;
        _host.Modules[Base + "dep.js"] = """
            try { globalThis.ns.value; } catch (e) { console.log('inner ' + e.constructor.name); }
            export const value = 1;
            throw new RangeError('boom');
            """;

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("inner TypeError\nRangeError", output);
    }

    [Fact]
    public void DynamicImportDeferDoesNotEvaluate()
    {
        _host.Modules[Base + "main.js"] = """
            import.defer('./dep.js').then(ns => {
              console.log('loaded ' + ns[Symbol.toStringTag]);
              console.log(ns.value);
            });
            """;
        _host.Modules[Base + "dep.js"] = "console.log('dep'); export const value = 7;";

        var (result, output) = Run("main.js");

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("loaded Deferred Module\ndep\n7", output);
    }

    [Fact]
    public void SourcePhaseImportOfAJavaScriptModuleIsASyntaxError()
    {
        _host.Modules[Base + "main.js"] = "import source x from './dep.js'; console.log('main');";
        _host.Modules[Base + "dep.js"] = "console.log('dep');";
        _host.Modules[Base + "dynamic.js"] = "import.source('./dep.js').catch(e => console.log(e.constructor.name + ': ' + e.message));";

        var (result, output) = Run("main.js");
        var (dynamic, dynamicOutput) = Run("dynamic.js");

        Assert.False(result.Succeeded);
        Assert.Contains("SyntaxError", result.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, output);
        Assert.True(dynamic.Succeeded, dynamic.Error?.Message);
        Assert.Equal("SyntaxError: Source phase import object is not available for requested module './dep.js'", dynamicOutput);
    }
}
