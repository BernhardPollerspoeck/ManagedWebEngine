namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Generators, async generators, yield*, for await and Array.fromAsync (#1414).</summary>
public sealed class GeneratorTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public GeneratorTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    /// <summary>Runs the script, then the host's event loop; the console lines.</summary>
    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(_realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void GeneratorObjectsNextReturnAndThrow()
    {
        var output = Run("""
            function* g(a) { const x = yield a; const y = yield x * 2; return x + y; }
            const it = g(1);
            const r = [it.next('ignored'), it.next(5), it.next(7), it.next()].map(r => r.value + ':' + r.done);
            console.log(r.join(' '));
            const o = { *m() { yield 1; yield 2; } };
            class C { *[Symbol.iterator]() { yield* [3, 4]; } static *s() { yield 5; } }
            console.log([...o.m(), ...new C(), ...C.s()].join(','));
            const t = g(0); t.next();
            try { t.throw(new Error('boom')); } catch (e) { console.log('thrown ' + e.message + ' ' + JSON.stringify(t.next())); }
            const early = g(9);
            console.log(JSON.stringify(early.return(4)) + ' ' + JSON.stringify(early.next()));
            console.log(Object.prototype.toString.call(g()));
            """);
        Assert.Equal("1:false 10:false 12:true undefined:true\n1,2,3,4,5\nthrown boom {\"done\":true}\n{\"value\":4,\"done\":true} {\"done\":true}\n[object Generator]",
            output);
    }

    [Fact]
    public void FinallyRunsOnEarlyReturnAndCatchSeesThrow()
    {
        var output = Run("""
            const log = [];
            function* g() {
              try { yield 1; yield 2; } finally { log.push('finally'); }
            }
            const it = g();
            it.next();
            log.push(JSON.stringify(it.return(42)));
            function* h() { try { yield 1; } catch (e) { log.push('caught ' + e); yield 'recovered'; } }
            const j = h(); j.next();
            log.push(j.throw('x').value);
            for (const v of g()) { if (v === 1) break; }
            console.log(log.join(' | '));
            """);
        Assert.Equal("finally | {\"value\":42,\"done\":true} | caught x | recovered | finally", output);
    }

    [Fact]
    public void AJumpOutOfFinallyOverridesReturn()
    {
        var output = Run("""
            const log = [];
            function* r() { try { yield 1; } finally { return 'x'; } }
            const a = r(); a.next();
            log.push(JSON.stringify(a.return(42)));
            function* b() { for (let i = 0; i < 2; i++) { try { yield i; } finally { break; } } yield 'after break'; }
            const bi = b(); bi.next();
            log.push(JSON.stringify(bi.return(1)), JSON.stringify(bi.next()));
            function* c() { for (let i = 0; i < 2; i++) { try { yield i; } finally { continue; } } return 'loop done'; }
            const ci = c(); ci.next();
            log.push(JSON.stringify(ci.return(2)), JSON.stringify(ci.next()), JSON.stringify(ci.next()));
            async function* ar() { try { yield 1; } finally { return 'async x'; } }
            const ai = ar();
            ai.next().then(() => ai.return(5)).then(v => { log.push(JSON.stringify(v)); console.log(log.join(' | ')); });
            """);
        Assert.Equal("""{"value":"x","done":true} | {"value":"after break","done":false} | {"done":true} | """
            + """{"value":1,"done":false} | {"value":"loop done","done":true} | {"done":true} | {"value":"async x","done":true}""", output);
    }

    [Fact]
    public void YieldStarDelegatesToGeneratorsAndPlainIteratorsWithReturnAndThrow()
    {
        var output = Run("""
            const log = [];
            function* inner() { try { const v = yield 'a'; log.push('inner got ' + v); yield 'b'; return 'inner done'; } finally { log.push('inner finally'); } }
            function* outer() { const r = yield* inner(); log.push('result ' + r); yield 'c'; }
            log.push([...outer()].join(''));
            const o = outer(); o.next(); o.next('v');
            log.push(JSON.stringify(o.return('stop')));
            const plain = {
              [Symbol.iterator]() { return this; },
              next(v) { log.push('next ' + v); return { value: 'p', done: false }; },
              return(v) { log.push('return ' + v); return { value: 'closed', done: true }; },
              throw(e) { log.push('throw ' + e); return { value: 'handled', done: false }; },
            };
            function* d() { yield* plain; }
            const it = d();
            it.next('first'); it.next('second');
            log.push(it.throw('err').value);
            log.push(JSON.stringify(it.return('r')));
            const noThrow = { [Symbol.iterator]() { return this; }, next() { return { done: false }; }, return() { log.push('closed by throw'); return {}; } };
            const n = (function* () { yield* noThrow; })(); n.next();
            try { n.throw(1); } catch (e) { log.push(e.constructor.name); }
            console.log(log.join('\n'));
            """);
        Assert.Equal("""
            inner got undefined
            inner finally
            result inner done
            abc
            inner got v
            inner finally
            {"value":"stop","done":true}
            next undefined
            next second
            throw err
            handled
            return r
            {"value":"closed","done":true}
            closed by throw
            TypeError
            """.Replace("\r", string.Empty), output);
    }

    [Fact]
    public void ForAwaitOverAsyncGeneratorAndArrayOfPromises()
    {
        var output = Run("""
            async function* ag() { yield 1; yield await Promise.resolve(2); yield Promise.resolve(3); return 4; }
            (async () => {
              const seen = [];
              for await (const v of ag()) seen.push(v);
              for await (const v of [Promise.resolve('a'), 'b', new Promise(r => setTimeout(() => r('c'), 0))]) seen.push(v);
              const it = ag();
              const all = await Promise.all([it.next(), it.next(), it.next(), it.next(), it.next()]);
              seen.push(all.map(r => r.value + ':' + r.done).join(' '));
              async function* d() { yield* ag(); yield* ['x', Promise.resolve('y')]; }
              for await (const v of d()) seen.push(v);
              seen.push((await Array.fromAsync(ag(), x => x * 10)).join(','));
              seen.push((await Array.fromAsync([Promise.resolve(1), 2])).join(','));
              seen.push((await Array.fromAsync({ length: 2, 0: 'q', 1: Promise.resolve('r') })).join(','));
              console.log(seen.join(' '));
            })().catch(e => console.log('error ' + e));
            """);
        Assert.Equal("1 2 3 a b c 1:false 2:false 3:false 4:true undefined:true 1 2 3 x y 10,20,30 1,2 q,r", output);
    }

    [Fact]
    public void DeepGeneratorRecursionAndLongIterationDoNotGrowTheStack()
    {
        var output = Run("""
            function* count(n) { for (let i = 0; i < n; i++) yield i; }
            let sum = 0;
            for (const v of count(100000)) sum += v;
            function* tree(depth) { if (depth > 0) { yield* tree(depth - 1); } yield depth; }
            let last = -1, items = 0;
            for (const v of tree(200)) { last = v; items++; }
            function* chain(n) { let i = 0; while (i < n) { yield* [i]; i++; } }
            let k = 0;
            for (const _ of chain(50000)) k++;
            console.log(sum + ' ' + items + ' ' + last + ' ' + k);
            """);
        Assert.Equal("4999950000 201 200 50000", output);
    }
}
