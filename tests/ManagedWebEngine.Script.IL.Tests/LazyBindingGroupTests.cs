using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGl.Tests;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The binding groups outside the DOM core install on the first access to their global names (#1623): the global object's
/// properties are the same before and after, and the same as in a realm that installed them at once.
/// </summary>
public sealed class LazyBindingGroupTests
{
    // Every own property of the global: name, kind and attributes, in order (the values are the realm's own objects).
    private const string Describe = """
        Object.getOwnPropertyNames(globalThis).map(n => {
          const d = Object.getOwnPropertyDescriptor(globalThis, n);
          return n + ':' + ('value' in d ? 'v' + (d.writable ? 'w' : '') : 'a') + (d.enumerable ? 'e' : '') + (d.configurable ? 'c' : '');
        }).join(',')
        """;

    private static IScriptRealm NewRealm(ILScriptEngine engine, TestHost host)
    {
        var document = new Document(Url.TryParse("https://example.test/frame.html", null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html"));
        return engine.CreateRealm(new ScriptRealmOptions("https://example.test/frame.html", host) { Document = document, SecureContext = true });
    }

    // The value of the script's last expression as console.log prints it.
    private static string Eval(IScriptRealm realm, TestHost host, string script)
    {
        host.Lines.Clear();
        var result = realm.Evaluate(new ScriptSource("console.log(String(eval(" + System.Text.Json.JsonSerializer.Serialize(script) + ")))", "lazy.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return Assert.Single(host.Lines);
    }

    [Fact]
    public void The_global_properties_are_the_same_before_and_after_the_first_access_and_as_in_the_first_realm()
    {
        var engine = new ILScriptEngine();
        var host = new TestHost { Wasm = new WasmCompilerEngine() };
        // The engine's first realm installs the groups at once; every later one on first access.
        var eager = NewRealm(engine, host);
        var lazy = NewRealm(engine, host);
        var expected = Eval(eager, host, Describe);
        var global = (JsGlobalObject)((Realm)lazy).GlobalObject;
        Assert.Equal(0, ((JsGlobalObject)((Realm)eager).GlobalObject).PendingNames);
        var pending = global.PendingNames;
        Assert.True(pending > 20, $"{pending} pending names");
        Assert.Contains("AudioContext:vwc", expected, StringComparison.Ordinal);
        Assert.Contains("WebAssembly:vwc", expected, StringComparison.Ordinal);
        Assert.Contains("indexedDB:aec", expected, StringComparison.Ordinal);
        Assert.Contains("VideoFrame:vwc", expected, StringComparison.Ordinal);

        // The names alone install nothing and are the same; in and hasOwn install the group they ask about and tell the same.
        var names = "Object.getOwnPropertyNames(globalThis).join(',')";
        Assert.Equal(Eval(eager, host, names), Eval(lazy, host, names));
        Assert.Equal(pending, global.PendingNames);
        Assert.Equal("true true", Eval(lazy, host, "String('OfflineAudioContext' in globalThis) + ' ' + String(Object.hasOwn(globalThis, 'IDBFactory'))"));
        Assert.True(global.PendingNames is > 0 and var left && left < pending);
        Assert.Equal(Eval(eager, host, Describe), Eval(lazy, host, Describe));

        // After the first access: the real values in the same places.
        Assert.Equal("function function object function", Eval(lazy, host, "typeof AudioContext + ' ' + typeof VideoFrame + ' ' + typeof WebAssembly + ' ' + typeof IDBKeyRange"));
        Assert.Equal(0, global.PendingNames);
        Assert.Equal(expected, Eval(lazy, host, Describe));
        Assert.Equal("true true 3", Eval(lazy, host, """
            [indexedDB instanceof IDBFactory, new AudioBuffer({ length: 1, sampleRate: 8000 }) instanceof AudioBuffer,
              new WebAssembly.Instance(new WebAssembly.Module(new Uint8Array([0,97,115,109,1,0,0,0, 1,7,1,96,2,127,127,1,127, 3,2,1,0,
                7,7,1,3,97,100,100,0,0, 10,9,1,7,0,32,0,32,1,106,11]))).exports.add(1, 2)].join(' ')
            """));
    }

    [Fact]
    public void A_page_that_sets_or_deletes_a_pending_name_sees_what_it_did()
    {
        var engine = new ILScriptEngine();
        var host = new TestHost { Wasm = new WasmCompilerEngine() };
        _ = NewRealm(engine, host);
        var realm = NewRealm(engine, host);
        Assert.Equal("7 false undefined function", Eval(realm, host, """
            AudioContext = 7;
            delete globalThis.WebAssembly;
            [AudioContext, 'WebAssembly' in globalThis, typeof WebAssembly, typeof OfflineAudioContext].join(' ')
            """));
    }

    [Fact]
    public void WebGl_installs_on_its_first_context_and_getContext_stays_one_function()
    {
        var engine = new ILScriptEngine();
        var host = new TestHost
        {
            WebGl = (attributes, webgl2) => new WebGlContext(new FakeGles(), 300, 150, attributes, () => { }, () => { }, webgl2),
        };
        var eager = NewRealm(engine, host);
        var realm = NewRealm(engine, host);
        var global = (JsGlobalObject)((Realm)realm).GlobalObject;
        var pending = global.PendingNames;
        // A 2D context and no id at all leave WebGL pending and answer as in the realm that installed it at once; getContext is
        // the same function before and after.
        const string Others = """
            globalThis.before = HTMLCanvasElement.prototype.getContext;
            globalThis.canvas = document.createElement('canvas');
            [String(canvas.getContext('2d')), canvas.getContext() === null, before.name, before.length].join(' ')
            """;
        Assert.Equal(Eval(eager, host, Others), Eval(realm, host, Others));
        Assert.EndsWith("true getContext 2", Eval(realm, host, "[canvas.getContext() === null, before.name, before.length].join(' ')"), StringComparison.Ordinal);
        Assert.Equal(pending, global.PendingNames);
        Assert.Equal("true true true true null", Eval(realm, host, """
            const gl = document.createElement('canvas').getContext('webgl2');
            const second = document.createElement('canvas');
            [gl instanceof WebGL2RenderingContext, gl.getParameter(gl.MAX_TEXTURE_SIZE) > 0, HTMLCanvasElement.prototype.getContext === before,
              second.getContext('webgl') instanceof WebGLRenderingContext, String(second.getContext('2d'))].join(' ')
            """));
        Assert.True(global.PendingNames < pending);
    }
}
