using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The JavaScript API of WebAssembly in the own engine (#1496), on the shared script and the real WebAssembly engine.</summary>
public sealed class WasmBindingsTests
{
    // (module (memory (export "mem") 1) (func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add))
    private const string AddModule = "[0,97,115,109,1,0,0,0, 1,7,1,96,2,127,127,1,127, 3,2,1,0, 5,3,1,0,1, " +
        "7,13,2,3,97,100,100,0,0,3,109,101,109,2,0, 10,9,1,7,0,32,0,32,1,106,11]";

    // (module (func (export "spin") (loop (br 0))))
    private const string SpinModule = "[0,97,115,109,1,0,0,0, 1,4,1,96,0,0, 3,2,1,0, 7,8,1,4,115,112,105,110,0,0, 10,9,1,7,0,3,64,12,0,11,11]";

    private static (string Lines, ScriptResult Result) Run(string script, ScriptLimits? limits = null, bool crossOriginIsolated = false)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html"));
        var host = new TestHost { Wasm = new WasmCompilerEngine() };
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host)
        {
            Document = document,
            Limits = limits ?? ScriptLimits.Default,
            CrossOriginIsolated = crossOriginIsolated,
        });
        var result = realm.Evaluate(new ScriptSource(script, "wasm.js"));
        host.RunEventLoop(realm);
        return (string.Join("|", host.Lines), result);
    }

    [Fact]
    public void Modules_compile_instantiate_and_share_their_memory_and_values_with_script()
    {
        var (lines, result) = Run($$"""
            const bytes = new Uint8Array({{AddModule}});
            console.log(WebAssembly.validate(bytes));
            const module = new WebAssembly.Module(bytes);
            console.log(WebAssembly.Module.exports(module).map(e => e.name + ':' + e.kind).join(','));
            const instance = new WebAssembly.Instance(module, {});
            console.log(instance.exports.add(2, 40));
            console.log(instance.exports.add.length);
            const memory = instance.exports.mem;
            console.log(memory instanceof WebAssembly.Memory);
            console.log(memory.buffer.byteLength);
            new Uint8Array(memory.buffer)[0] = 7;
            const old = memory.buffer;
            console.log(memory.grow(1));
            console.log(old.detached);
            console.log(memory.buffer.byteLength);
            console.log(new Uint8Array(memory.buffer)[0]);
            const global = new WebAssembly.Global({ value: 'i64', mutable: true }, 5n);
            global.value = 6n;
            console.log(typeof global.value + ' ' + global.value);
            try { new WebAssembly.Module(new Uint8Array([0, 1, 2])); } catch (e) { console.log(e instanceof WebAssembly.CompileError); }
            const shared = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
            console.log(Object.prototype.toString.call(shared.buffer));
            console.log(shared.buffer === shared.buffer);
            WebAssembly.instantiate(bytes).then(r => console.log('async ' + r.instance.exports.add(1, 2)));
            """);
        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("true|add:function,mem:memory|42|2|true|65536|1|true|131072|7|bigint 6|true|[object SharedArrayBuffer]|true|async 3", lines);
    }

    [Theory]
    [InlineData(true, "true 3|DataCloneError|true 42 7")]
    [InlineData(false, "true 3|DataCloneError|DataCloneError")]
    public void A_module_and_a_shared_memory_clone_as_themselves_and_an_unshared_memory_does_not(bool isolated, string expected)
    {
        // #1572, as Jint's: the structured clone carries the compiled module and the shared memory itself (in the same realm
        // the clone is the realm's one wrapper of it), not a copy; an unshared memory is a DataCloneError.
        var (lines, result) = Run($$"""
            const module = new WebAssembly.Module(new Uint8Array({{AddModule}}));
            const clone = structuredClone(module);
            console.log(clone instanceof WebAssembly.Module, new WebAssembly.Instance(clone).exports.add(1, 2));
            try { structuredClone(new WebAssembly.Memory({ initial: 1 })); } catch (e) { console.log(e.name); }
            try {
              const shared = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
              new Int32Array(shared.buffer)[1] = 42;
              const copy = structuredClone(shared);
              new Int32Array(copy.buffer)[2] = 7;
              console.log(copy instanceof WebAssembly.Memory, new Int32Array(copy.buffer)[1], new Int32Array(shared.buffer)[2]);
            } catch (e) { console.log(e.name); }
            """, crossOriginIsolated: isolated);
        Assert.True(result.Error is null, result.Error?.Message);
        Assert.Equal(expected, lines);
    }

    [Fact]
    public void A_shared_memory_posted_to_another_realm_shares_its_bytes_lock_and_waiters()
    {
        // #1572: the receiving realm's buffer is over the sender's block, so its notify wakes the sender's waitAsync; the
        // buffer of the grown memory keeps its length when posted.
        var wasm = new WasmCompilerEngine();
        (IScriptRealm Realm, TestHost Host) NewRealm()
        {
            var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
            document.AppendChild(document.CreateElement("html"));
            var host = new TestHost { Wasm = wasm };
            return (new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host)
            {
                Document = document,
                CrossOriginIsolated = true,
            }), host);
        }

        var (from, fromHost) = NewRealm();
        var (to, toHost) = NewRealm();
        Assert.True(from.Evaluate(new ScriptSource("""
            var memory = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
            var view = new Int32Array(memory.buffer);
            view[1] = 42;
            Atomics.waitAsync(view, 0, 0).value.then(result => console.log('woken ' + result + ' ' + view[2]));
            """, "from.js")).Succeeded);
        var data = from.Serialize(new ScriptArgument(ObjectId: Handle(from, "memory")));

        ScriptCallback? onMessage = null;
        to.DefineGlobal("listen", new ScriptFunction(arguments =>
        {
            onMessage = arguments[0] as ScriptCallback;
            return null;
        }));
        Assert.True(to.Evaluate(new ScriptSource("""
            listen(m => {
              if (m instanceof SharedArrayBuffer) {
                console.log(m.byteLength, new Int32Array(m)[20000]);
                return;
              }
              const view = new Int32Array(m.buffer);
              view[2] = 7;
              console.log(m instanceof WebAssembly.Memory, view[1], Atomics.add(view, 3, 1), Atomics.notify(view, 0));
            });
            """, "to.js")).Succeeded);
        Assert.True(to.Invoke(onMessage!, [data]).Succeeded);
        Assert.Equal(["true 42 0 1"], toHost.Lines);
        fromHost.RunEventLoop(from);
        Assert.Equal(["woken ok 7"], fromHost.Lines);

        // The buffer of the memory after it grew is a block of its own: posted on its own, it keeps its length.
        Assert.True(from.Evaluate(new ScriptSource("memory.grow(1); new Int32Array(memory.buffer)[20000] = 5;", "grow.js")).Succeeded);
        toHost.Lines.Clear();
        Assert.True(to.Invoke(onMessage!, [from.Serialize(new ScriptArgument(ObjectId: Handle(from, "memory.buffer")))]).Succeeded);
        Assert.Equal(["131072 5"], toHost.Lines);
    }

    [Fact]
    public void A_call_that_runs_past_its_own_time_limit_is_stopped()
    {
        var (_, result) = Run($$"""
            const instance = new WebAssembly.Instance(new WebAssembly.Module(new Uint8Array({{SpinModule}})), {});
            instance.exports.spin();
            """, ScriptLimits.Default with { WasmCallTimeout = TimeSpan.FromMilliseconds(50) });
        Assert.False(result.Succeeded);
        Assert.Equal(ScriptErrorKind.Limit, result.Error!.Kind);
        Assert.Equal("The WebAssembly code ran longer than the time limit and was stopped.", result.Error.Message);
    }

    /// <summary>The handle of the object an expression gives.</summary>
    private static string Handle(IScriptRealm realm, string expression) =>
        realm.EvaluateValue(expression, new ScriptValueOptions()).Result.Value?.ObjectId ?? throw new InvalidOperationException(expression);
}
