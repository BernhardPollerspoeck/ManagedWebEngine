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
        // The engine's own types: the agent's SharedArrayBuffer over the same memory, as a worker's would be.
        var slot = ((Realm)main).GlobalObject.GetOwn("i32") ?? throw new InvalidOperationException("No i32 on the global");
        var buffer = ((JsTypedArray)slot.Value).Buffer;
        var shared = new JsArrayBuffer(((Realm)agent).SharedArrayBufferPrototype, buffer.Shared!);
        ((Realm)agent).GlobalObject.DefineOwn("sab", new PropertySlot(shared, PropertyFlags.All));

        var waiting = Task.Run(() => Run(agent, agentHost, "console.log(Atomics.wait(new Int32Array(sab), 0, 0))"),
            TestContext.Current.CancellationToken);
        // Waits for the state (the agent is on the waiter list), never for a fixed time.
        SpinWait.SpinUntil(() =>
        {
            lock (buffer.Shared!.Gate)
            {
                return buffer.Shared.Waiters.Count == 1;
            }
        }, TimeSpan.FromSeconds(30));
        Assert.Equal("1", Run(main, mainHost, "console.log(Atomics.notify(i32, 0, 1))"));
        Assert.Equal("ok", await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }
}
