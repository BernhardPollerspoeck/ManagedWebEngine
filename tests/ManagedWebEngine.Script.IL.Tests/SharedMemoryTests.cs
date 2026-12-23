using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>SharedArrayBuffer and Atomics (#1469): the global only when isolated, growing, the atomic operations, wait and notify.</summary>
public sealed class SharedMemoryTests
{
    private static (IScriptRealm Realm, TestHost Host) NewRealm(bool isolated = true, Document? document = null)
    {
        var host = new TestHost();
        return (new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", host) { CrossOriginIsolated = isolated, Document = document }), host);
    }

    private static string Run(IScriptRealm realm, TestHost host, string script)
    {
        host.Lines.Clear();
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("\n", host.Lines);
    }

    [Fact]
    public void OnlyACrossOriginIsolatedRealmHasSharedArrayBuffer()
    {
        var (open, openHost) = NewRealm(isolated: false);
        Assert.Equal("undefined object", Run(open, openHost, "console.log(typeof SharedArrayBuffer, typeof Atomics)"));
        var (isolated, isolatedHost) = NewRealm();
        Assert.Equal("function [object SharedArrayBuffer]", Run(isolated, isolatedHost,
            "console.log(typeof SharedArrayBuffer, Object.prototype.toString.call(new SharedArrayBuffer(1)))"));
    }

    [Fact]
    public void GrowableBufferGrowsAndLengthTrackingViewsFollow()
    {
        var (realm, host) = NewRealm();
        Assert.Equal("4 16 true 8 2 RangeError TypeError", Run(realm, host, """
            var sab = new SharedArrayBuffer(4, { maxByteLength: 16 });
            var view = new Int32Array(sab);
            var before = sab.byteLength;
            sab.grow(8);
            var shrink; try { sab.grow(4); } catch (e) { shrink = e.name; }
            var asArrayBuffer; try { ArrayBuffer.prototype.slice.call(sab); } catch (e) { asArrayBuffer = e.name; }
            console.log(before, sab.maxByteLength, sab.growable, sab.byteLength, view.length, shrink, asArrayBuffer);
            """));
    }

    [Fact]
    public void AtomicOperationsReturnTheOldValueAndWrapAtTheElementWidth()
    {
        var (realm, host) = NewRealm();
        Assert.Equal("250 4 4 7 255 7 5 -1n 1 true", Run(realm, host, """
            var u8 = new Uint8Array(new SharedArrayBuffer(4));
            u8[0] = 250;
            var r = [Atomics.add(u8, 0, 10), Atomics.load(u8, 0)];
            r.push(Atomics.compareExchange(u8, 0, 4, 7), Atomics.load(u8, 0));
            r.push(Atomics.store(u8, 1, 255), Atomics.exchange(u8, 0, 5), Atomics.load(u8, 0));
            var big = new BigInt64Array(new SharedArrayBuffer(8));
            Atomics.sub(big, 0, 1n);
            r.push(Atomics.load(big, 0) + 'n', Atomics.and(new Int32Array(new ArrayBuffer(4)), 0, 1) + 1, Atomics.isLockFree(4));
            console.log(r.join(' '));
            """));
    }

    [Fact]
    public void WaitThrowsInTheRealmOfADocumentAndTimesOutElsewhere()
    {
        var (window, windowHost) = NewRealm(document: new Document(Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException()));
        Assert.Equal("TypeError", Run(window, windowHost,
            "try { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 0); } catch (e) { console.log(e.name); }"));
        var (worker, workerHost) = NewRealm();
        Assert.Equal("timed-out not-equal TypeError", Run(worker, workerHost, """
            var i32 = new Int32Array(new SharedArrayBuffer(8));
            var plain; try { Atomics.wait(new Int32Array(4), 0, 0, 0); } catch (e) { plain = e.name; }
            console.log(Atomics.wait(i32, 0, 0, 1), Atomics.wait(i32, 0, 1), plain);
            """));
    }

    [Fact]
    public void WaitAsyncSettlesOnNotifyAndOnTimeout()
    {
        var (realm, host) = NewRealm();
        Assert.Equal("true 1 false not-equal\nok\ntimed-out", Run(realm, host, """
            var i32 = new Int32Array(new SharedArrayBuffer(8));
            var first = Atomics.waitAsync(i32, 0, 0);
            var second = Atomics.waitAsync(i32, 1, 0, 10);
            var other = Atomics.waitAsync(i32, 0, 1);
            console.log(first.async, Atomics.notify(i32, 0), other.async, other.value);
            first.value.then(v => console.log(v));
            second.value.then(v => console.log(v));
            """));
    }

    [Fact]
    public async Task NotifyWakesAWaiterOfAnotherRealmOnAnotherThread()
    {
        var (main, mainHost) = NewRealm();
        var (agent, agentHost) = NewRealm();
        Run(main, mainHost, "var i32 = new Int32Array(new SharedArrayBuffer(8));");
        // As a worker gets it: the structured clone of the buffer, received by a message callback.
        var data = main.Serialize(new ScriptArgument(ObjectId: Handle(main, "i32.buffer")));
        ScriptCallback? onMessage = null;
        agent.DefineGlobal("listen", new ScriptFunction(arguments =>
        {
            onMessage = arguments[0] as ScriptCallback;
            return null;
        }));
        Run(agent, agentHost, "var sab; listen(function (data) { sab = data; });");
        Assert.True(agent.Invoke(onMessage!, [data]).Succeeded);

        var waiting = Task.Run(() => Run(agent, agentHost, "console.log(sab instanceof SharedArrayBuffer, Atomics.wait(new Int32Array(sab), 0, 0))"),
            TestContext.Current.CancellationToken);
        // Waits for the state: notify wakes nobody (0) until the agent waits on the same memory.
        Assert.True(SpinWait.SpinUntil(() =>
        {
            mainHost.Lines.Clear();
            Assert.True(main.Evaluate(new ScriptSource("console.log(Atomics.notify(i32, 0, 1))", "notify.js")).Succeeded);
            return mainHost.Lines.SequenceEqual(["1"]);
        }, TimeSpan.FromSeconds(30)));
        Assert.Equal("true ok", await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TheStructuredCloneCopiesGraphsMovesTransferredBuffersAndRefusesWhatItCannotClone()
    {
        var (from, fromHost) = NewRealm();
        var (to, toHost) = NewRealm();
        Run(from, fromHost, """
            var moved = new ArrayBuffer(4);
            new Uint8Array(moved)[0] = 7;
            var graph = { date: new Date(5), re: /a+/gi, map: new Map([[1, 'one']]), set: new Set(['x']), list: [1, , 'b'],
              bytes: new Uint8Array(moved, 1, 2), big: 10n, nothing: undefined };
            graph.self = graph;
            """);
        var data = from.Serialize(new ScriptArgument(ObjectId: Handle(from, "graph")), [new ScriptArgument(ObjectId: Handle(from, "moved"))]);
        Assert.Equal("0 true", Run(from, fromHost, "console.log(moved.byteLength, moved.detached)"));

        ScriptCallback? onMessage = null;
        to.DefineGlobal("listen", new ScriptFunction(arguments =>
        {
            onMessage = arguments[0] as ScriptCallback;
            return null;
        }));
        Run(to, toHost, """
            listen(function (g) {
              console.log(g.self === g, g.date.getTime(), String(g.re), g.map.get(1), g.set.has('x'), g.list.length, 1 in g.list,
                g.bytes.length, g.bytes.byteOffset, new Uint8Array(g.bytes.buffer)[0], g.big === 10n, 'nothing' in g);
            });
            """);
        toHost.Lines.Clear();
        Assert.True(to.Invoke(onMessage!, [data]).Succeeded);
        Assert.Equal("true 5 /a+/gi one true 3 false 2 1 7 true true", string.Join("\n", toHost.Lines));

        Run(from, fromHost, "var fn = function () {}; var shared = new SharedArrayBuffer(1);");
        Assert.Equal("DataCloneError", Assert.Throws<ManagedWebEngine.Dom.DomException>(
            () => from.Serialize(new ScriptArgument(ObjectId: Handle(from, "({ fn: fn })")))).Name);
        var (open, _) = NewRealm(isolated: false);
        Assert.Equal("DataCloneError", Assert.Throws<ManagedWebEngine.Dom.DomException>(
            () => open.Deserialize(from.Serialize(new ScriptArgument(ObjectId: Handle(from, "shared"))), new ScriptValueOptions())).Name);
    }

    /// <summary>The handle of the object an expression gives.</summary>
    private static string Handle(IScriptRealm realm, string expression) =>
        realm.EvaluateValue(expression, new ScriptValueOptions()).Result.Value?.ObjectId ?? throw new InvalidOperationException(expression);
}
