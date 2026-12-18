namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Map, Set, the weak collections, ArrayBuffer, typed arrays, DataView and BigInt (#1413), run through the contract. Its
/// tests force full garbage collections, so they run alone: in parallel they slow the other classes' time-limited scripts.
/// </summary>
[Collection(nameof(CollectionsBinaryBigIntTests))]
public sealed class CollectionsBinaryBigIntTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public CollectionsBinaryBigIntTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        _host.Lines.Clear();
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    private string? ErrorName(string script) => _realm.Evaluate(new ScriptSource(script, "error.js")).Error?.Name;

    private static void CollectGarbage()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Fact]
    public void MapIterationSeesEntriesAddedAndSkipsEntriesDeletedWhileItRuns()
    {
        Assert.Equal("a,c,d,e|1|0", Run("""
            var map = new Map([['a', 1], ['b', 2], ['c', 3]]);
            var seen = [];
            for (var [key] of map) {
              seen.push(key);
              if (key === 'a') { map.delete('b'); map.set('d', 4); }
              if (key === 'c') { map.delete('a'); map.set('e', 5); }
            }
            var set = new Set([1, 2]);
            var visits = 0;
            set.forEach(function (v) { visits++; if (visits === 1) { set.clear(); set.add(9); } });
            // Many deletions compact the table under a running iterator; it goes on at the right entry.
            var big = new Map();
            for (var i = 0; i < 100; i++) big.set(i, i);
            var it = big.keys();
            it.next();
            for (var i = 0; i < 99; i++) big.delete(i);
            console.log(seen.join() + '|' + (it.next().value === 99 ? 1 : 0) + '|' + (visits === 2 ? 0 : 1));
            """));
        Assert.Equal("true 1 true 2 a,b", Run("""
            var m = new Map(); m.set(NaN, 1); m.set(-0, 2);
            var g = Map.groupBy([1, 2, 3], x => x % 2 ? 'odd' : 'even');
            console.log(m.has(NaN), m.get(NaN), m.has(0), m.get(+0), [...new Set(['a', 'b', 'a'])].join());
            """));
        Assert.Equal("1,2,3 2 1 true", Run("""
            var a = new Set([1, 2]), b = new Set([2, 3]);
            console.log([...a.union(b)].join(), [...a.intersection(b)].join(), [...a.difference(b)].join(), a.isSubsetOf(new Set([1, 2, 5])));
            """));
    }

    [Fact]
    public void IteratingALongLivedMapOftenKeepsItsIteratorListSmall()
    {
        Assert.Equal("60000", Run("""
            var map = new Map([[1, 1], [2, 2], [3, 3]]);
            var set = new Set([1, 2]);
            var sum = 0;
            for (var i = 0; i < 5000; i++) {
              for (var [, value] of map) sum += value;
              map.forEach(function (value) { sum += value; });
              set.intersection(new Set([2]));
              set.isSubsetOf(set);
            }
            console.log(sum);
            """));
        var global = ((Realm)_realm).GlobalObject;
        // Finished iterators and cursors leave the list on the next pruning; only the live ones would stay.
        Assert.True(((JsCollection)global.GetOwn("map")!.Value).Table.TrackedIterators <= 32);
        Assert.True(((JsCollection)global.GetOwn("set")!.Value).Table.TrackedIterators <= 32);
    }

    [Fact]
    public void WeakMapEntriesGoWithTheirKeyAfterGarbageCollection()
    {
        Run("""
            var weak = new WeakMap(), refs = {};
            (function () {
              var key = {}, value = { payload: 1 };
              weak.set(key, value);
              refs.key = new WeakRef(key);
              refs.value = new WeakRef(value);
              console.log(weak.has(key), weak.get(key) === value);
            })();
            """);
        CollectGarbage();
        Assert.Equal("undefined undefined", Run("console.log(String(refs.key.deref()), String(refs.value.deref()));"));
        Assert.Equal("TypeError", ErrorName("new WeakMap().set(1, 2);"));
        Assert.Equal("TypeError", ErrorName("new WeakSet().add(Symbol.for('registered'));"));
    }

    [Fact]
    public void FinalizationRegistryCallbacksRunAsHostTasks()
    {
        Run("""
            var registry = new FinalizationRegistry(held => console.log('cleaned ' + held));
            (function () { registry.register({}, 'first'); })();
            (function () { var token = {}; globalThis.token = token; registry.register({}, 'removed', token); })();
            registry.unregister(token);
            """);
        _host.Timers.Clear();
        CollectGarbage();
        // The dead target only queues the cleanup; the next script's end hands it to the host as a task (a timer, not a
        // microtask).
        Assert.Equal(string.Empty, Run("0;"));
        Assert.Empty(_host.Microtasks);
        var task = Assert.Single(_host.Timers);
        Assert.DoesNotContain("cleaned", string.Join("\n", _host.Lines));
        Assert.True(_realm.Invoke(task).Succeeded);
        Assert.Equal("cleaned first", string.Join("\n", _host.Lines));
    }

    [Fact]
    public void TypedArrayViewsFollowAResizedBuffer()
    {
        Assert.Equal("4 2 0,0,0,0|8 6 2|2 2|0 0 true|3 3", Run("""
            var buffer = new ArrayBuffer(4, { maxByteLength: 16 });
            var tracking = new Uint8Array(buffer);
            var fixed = new Uint8Array(buffer, 0, 2);
            var out = [tracking.length + ' ' + fixed.length + ' ' + tracking.join()];
            buffer.resize(8);
            tracking[7] = 7;
            var offset = new Uint8Array(buffer, 2);
            out.push(tracking.length + ' ' + offset.length + ' ' + fixed.length);
            buffer.resize(2);
            out.push(tracking.length + ' ' + fixed.length);
            buffer.resize(1);
            out.push(fixed.length + ' ' + fixed.byteOffset + ' ' + (fixed[0] === undefined));
            var moved = buffer.transfer(3);
            out.push(moved.byteLength + ' ' + new Uint8Array(moved).length);
            console.log(out.join('|'));
            """));
        Assert.Equal("TypeError", ErrorName("var b = new ArrayBuffer(2); b.transfer(); new Uint8Array(b);"));
        Assert.Equal("TypeError", ErrorName("var b = new ArrayBuffer(4, { maxByteLength: 8 }); var t = new Int32Array(b, 0, 1); b.resize(2); t.fill(1);"));
        Assert.Equal("258 -1 1,2,3 0.333251953125 2 4660", Run("""
            var dv = new DataView(new ArrayBuffer(8));
            dv.setUint16(0, 258);
            var i8 = new Int8Array([255]);
            var f16 = new Float16Array([1 / 3]);
            var u16 = new Uint16Array(new Uint8Array([0x34, 0x12]).buffer);
            console.log(dv.getUint16(0), i8[0], Array.from(new Float64Array([3, 1, 2]).sort()).join(), f16[0], new Uint8ClampedArray([2.5, 3.5])[0], u16[0]);
            """));
    }

    [Fact]
    public void BigIntsCalculateAndCompareWithNumbers()
    {
        Assert.Equal("bigint 1267650600228229401496703205376 3 -3 1 true false true true false 2 -1 18446744073709551615 -1 ff",
            Run("""
            var big = 2n ** 100n;
            var x = 5n;
            x++;
            console.log(typeof 1n, big, 7n / 2n, -7n / 2n, -7n % 2n === -1n ? 1 : 0, 1n < 2, 2n > 2.5, 1n == 1, 1n == '1', 1n === 1,
              BigInt.asIntN(2, 2n) === -2n ? 2 : 0, BigInt.asIntN(64, 2n ** 64n - 1n), BigInt.asUintN(64, -1n),
              new BigInt64Array([2n ** 63n * 2n - 1n])[0], (255n).toString(16));
            """));
        Assert.Equal("6 true 10 9007199254740993 9007199254740992", Run("""
            var y = 5n; y++;
            console.log(y, 0n ? false : true, BigInt('0xa'), 2n ** 53n + 1n, Number(2n ** 53n + 1n));
            """));
        Assert.Equal("TypeError", ErrorName("1n + 1;"));
        Assert.Equal("TypeError", ErrorName("+1n;"));
        Assert.Equal("TypeError", ErrorName("1n >>> 0n;"));
        Assert.Equal("RangeError", ErrorName("1n / 0n;"));
        Assert.Equal("RangeError", ErrorName("BigInt(1.5);"));
        Assert.Equal("SyntaxError", ErrorName("BigInt('1.5');"));
        Assert.Equal("TypeError", ErrorName("new BigInt(1);"));
        Assert.Equal("TypeError", ErrorName("JSON.stringify(1n);"));
    }
}

[CollectionDefinition(nameof(CollectionsBinaryBigIntTests), DisableParallelization = true)]
public sealed class GarbageCollectionTestsRunAlone;
