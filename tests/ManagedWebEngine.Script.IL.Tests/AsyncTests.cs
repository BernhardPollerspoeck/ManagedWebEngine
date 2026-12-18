namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Promise and async functions (#1411): jobs through the host, await as a resumable state machine.</summary>
public sealed class AsyncTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public AsyncTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    /// <summary>Runs the script, then the host's event loop; the console lines.</summary>
    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(_realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void MicrotasksRunBeforeTimersAndPromiseJobsInOrder()
    {
        var output = Run("""
            setTimeout(() => console.log('timer'), 0);
            Promise.resolve().then(() => console.log('then 1')).then(() => console.log('then 2'));
            queueMicrotask(() => console.log('microtask'));
            (async () => { console.log('async start'); await null; console.log('after await'); })();
            new Promise(r => { console.log('executor'); r(); });
            console.log('sync end');
            """);
        Assert.Equal("async start\nexecutor\nsync end\nthen 1\nmicrotask\nafter await\nthen 2\ntimer", output);
    }

    [Fact]
    public void AwaitInLoopsTryCatchAndFinally()
    {
        var output = Run("""
            async function f() {
              let log = [];
              for (let i = 0; i < 3; i++) { log.push(await i); }
              for (const x of [10, 20]) { log.push(x + await Promise.resolve(1)); }
              let n = 0;
              while (n < 2) { n += await 1; }
              try { log.push(await Promise.reject(new Error('boom'))); }
              catch (e) { log.push('caught ' + e.message + ' ' + await 'later'); }
              finally { log.push('finally ' + await 'too'); }
              try { return log.join(',') + ' n=' + n; } finally { await null; log.push('ignored'); }
            }
            f().then(v => console.log(v));
            """);
        Assert.Equal("0,1,2,11,21,caught boom later,finally too n=2", output);
    }

    [Fact]
    public void RejectionThroughAwaitAndAsyncMethodsAndArrows()
    {
        var output = Run("""
            async function inner() { await null; throw new TypeError('bad'); }
            const o = { async m(x) { return (await x) * 2; } };
            class C { async m() { return this.v + await 1; } constructor() { this.v = 1; } static async s() { return 's'; } }
            const arrow = async (a) => a + await Promise.resolve('!');
            (async () => {
              try { await inner(); } catch (e) { console.log(e.name + ': ' + e.message); }
              console.log(await o.m(Promise.resolve(21)), await new C().m(), await C.s(), await arrow('hi'));
              console.log(Object.prototype.toString.call(inner), inner() instanceof Promise, 'prototype' in inner);
            })();
            """);
        Assert.Equal("TypeError: bad\n42 2 s hi!\n[object AsyncFunction] true false\nUncaught (in promise) TypeError: bad", output);
    }

    [Fact]
    public void UnhandledRejectionIsReportedOnceAndHandledOnesAreNot()
    {
        var output = Run("""
            Promise.reject(new Error('lost'));
            const handled = Promise.reject(new Error('kept'));
            handled.catch(() => console.log('handled'));
            (async () => { throw 'plain'; })();
            """);
        Assert.Equal("handled\nUncaught (in promise) Error: lost\nUncaught (in promise) plain", output);
    }

    [Fact]
    public void DeepAwaitChainsDoNotGrowTheStack()
    {
        var output = Run("""
            async function count(n) { let sum = 0; for (let i = 0; i < n; i++) { sum += await i; } return sum; }
            async function chain(n) { return n === 0 ? 0 : 1 + await chain(n - 1); }
            count(10000).then(v => console.log(v));
            let p = Promise.resolve(0);
            for (let i = 0; i < 10000; i++) { p = p.then(v => v + 1); }
            p.then(v => console.log(v));
            chain(200).then(v => console.log(v));
            """);
        Assert.Equal(["10000", "200", "49995000"], output.Split('\n').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PromiseStatics()
    {
        var output = Run("""
            const log = (...a) => console.log(...a);
            Promise.all([1, Promise.resolve(2), { then(r) { r(3); } }]).then(v => log('all', v.join()));
            Promise.allSettled([1, Promise.reject('no')]).then(v => log('allSettled', JSON.stringify(v)));
            Promise.any([Promise.reject(1), Promise.reject(2)]).catch(e => log('any', e.name, e.errors.join()));
            Promise.race([new Promise(() => {}), Promise.resolve('fast')]).then(v => log('race', v));
            const { promise, resolve } = Promise.withResolvers();
            promise.finally(() => log('finally')).then(v => log('withResolvers', v));
            resolve('done');
            """);
        Assert.Contains("all 1,2,3", output);
        Assert.Contains("""allSettled [{"status":"fulfilled","value":1},{"status":"rejected","reason":"no"}]""", output);
        Assert.Contains("any AggregateError 1,2", output);
        Assert.Contains("race fast", output);
        Assert.Contains("finally", output);
        Assert.Contains("withResolvers done", output);
    }
}
