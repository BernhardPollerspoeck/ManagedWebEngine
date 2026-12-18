namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The object model and value representation (#1419): shapes, inline caches and their invalidation, dictionary mode, the
/// unboxed arithmetic and the lazily concatenated strings.
/// </summary>
public sealed class ObjectModelTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ObjectModelTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void ObjectsCreatedAlikeShareTheirShapes()
    {
        var a = new JsObject(null);
        var b = new JsObject(null);
        foreach (var o in new[] { a, b })
        {
            o.DefineOwn("x", new PropertySlot(1.0, PropertyFlags.All));
            o.DefineOwn("y", new PropertySlot(2.0, PropertyFlags.All));
        }

        Assert.Same(a.Shape, b.Shape);
        Assert.Equal(["x", "y"], a.Shape!.Keys);
        Assert.Same(a.Shape!.Parent, Shape.Root.Add("x"));

        // Another order is another shape; changing a value keeps the shape.
        var c = new JsObject(null);
        c.DefineOwn("y", new PropertySlot(2.0, PropertyFlags.All));
        c.DefineOwn("x", new PropertySlot(1.0, PropertyFlags.All));
        Assert.NotSame(a.Shape, c.Shape);
        var shape = a.Shape;
        a.DefineOwn("x", new PropertySlot(5.0, PropertyFlags.All));
        Assert.Same(shape, a.Shape);
    }

    [Fact]
    public void TheShapesOfObjectLiteralsAreSharedAcrossObjects()
    {
        Run("""
            var points = [];
            for (var i = 0; i < 3; i++) { points.push({ x: i, y: i }); }
            globalThis.points = points;
            """);
        var realm = (Realm)_realm;
        var points = (JsArray)Operations.Get(realm.GlobalObject, "points");
        var shapes = points.Items.Cast<JsObject>().Select(p => p.Shape).Distinct().ToList();
        Assert.Single(shapes);
        Assert.NotNull(shapes[0]);
    }

    [Fact]
    public void InlineCachesFollowPrototypeChangesAndDeletes()
    {
        var output = Run("""
            function read(o) { return o.m; }
            function write(o, v) { o.m = v; }
            var A = { m: 'A' }, B = { m: 'B' };
            var o = Object.create(A);
            var r = [];
            for (var i = 0; i < 3; i++) { r.push(read(o)); }
            Object.setPrototypeOf(o, B);
            r.push(read(o));
            var C = Object.create(A), d = Object.create(C);
            r.push(read(d));
            C.m = 'C';
            r.push(read(d));
            delete C.m;
            r.push(read(d));
            var own = Object.create(A);
            write(own, 'own');
            r.push(read(own));
            delete own.m;
            r.push(read(own));
            delete A.m;
            r.push(read(own));
            console.log(r.join());

            // A write site that added the property stops adding once the prototype gets a setter or a read-only property.
            function init(x) { x.v = 1; return x; }
            init({}); init({});
            var seen = [];
            Object.defineProperty(Object.prototype, 'v', { set: function (value) { seen.push(value); }, configurable: true });
            var plain = init({});
            console.log(seen.join() + ' ' + Object.keys(plain).length);
            delete Object.prototype.v;
            init({});
            Object.defineProperty(Object.prototype, 'v', { value: 0, writable: false, configurable: true });
            var frozen = init({});
            console.log(Object.keys(frozen).length + ' ' + frozen.v);
            delete Object.prototype.v;

            // An own-property site stops writing once the property became read-only or an accessor.
            var target = { w: 1 };
            for (var j = 0; j < 3; j++) { target.w = j; }
            Object.defineProperty(target, 'w', { writable: false });
            target.w = 99;
            Object.defineProperty(target, 'w', { get: function () { return 'getter'; } });
            console.log(target.w);

            // Polymorphic and megamorphic sites read the right property: 12 shapes from named adds.
            function make(n, v) {
              var o = {};
              if (n & 1) { o.a = 0; } if (n & 2) { o.b = 0; } if (n & 4) { o.c = 0; } if (n & 8) { o.d = 0; }
              o.v = v;
              return o;
            }
            var many = [];
            for (var k = 0; k < 12; k++) { many.push(make(k, k)); }
            var sum = 0;
            for (var n = 0; n < many.length; n++) { sum += many[n].v; }
            console.log(sum);
            """);
        Assert.Equal("A,A,A,B,A,C,A,own,A,\n1 0\n0 0\ngetter\n66", output);
    }

    [Fact]
    public void AnObjectGoesToDictionaryModeAfterManyPropertiesOrADelete()
    {
        var big = new JsObject(null);
        for (var i = 0; i < Shape.MaxProperties; i++)
        {
            big.DefineOwn("p" + i, new PropertySlot((double)i, PropertyFlags.All));
        }

        Assert.NotNull(big.Shape);
        big.DefineOwn("last", new PropertySlot(0.0, PropertyFlags.All));
        Assert.Null(big.Shape);
        Assert.Equal(Shape.MaxProperties + 1, big.NamedCount);
        Assert.Equal(7.0, big.GetOwn("p7")!.Value);
        Assert.Equal("p0", big.OwnKeys().First());
        Assert.Equal("last", big.OwnKeys().Last());

        // Deleting the last key goes back to the parent shape; any other key means dictionary mode.
        var small = new JsObject(null);
        small.DefineOwn("a", new PropertySlot(1.0, PropertyFlags.All));
        small.DefineOwn("b", new PropertySlot(2.0, PropertyFlags.All));
        Assert.True(small.DeleteOwn("b"));
        Assert.Same(Shape.Root.Add("a"), small.Shape);
        small.DefineOwn("b", new PropertySlot(2.0, PropertyFlags.All));
        small.DefineOwn("c", new PropertySlot(3.0, PropertyFlags.All));
        Assert.True(small.DeleteOwn("a"));
        Assert.Null(small.Shape);
        Assert.Equal(["b", "c"], small.OwnKeys());

        var output = Run("""
            var map = {};
            for (var i = 0; i < 200; i++) { map['key' + i] = i; }
            delete map.key5;
            var total = 0;
            for (var k in map) { total += map[k]; }
            console.log(Object.keys(map).length + ' ' + total + ' ' + map.key199 + ' ' + Object.keys(map)[5]);
            """);
        Assert.Equal("199 19895 199 key6", output);
    }

    [Fact]
    public void ArithmeticTreesKeepTheOperatorsSemantics()
    {
        var output = Run("""
            var log = [];
            function v(name, value) { return { valueOf: function () { log.push(name); return value; } }; }
            var r = [];
            r.push(1 / (0 * -1));
            r.push(1 + 2 + '3');
            r.push('1' + 2 + 3);
            r.push((5 % 3) * 2 - 1 / 4);
            r.push(v('a', 1) + v('b', 2) * v('c', 3));
            r.push(log.join(''));
            r.push(0.1 + 0.2);
            r.push(10n + 5n * 2n);
            try { r.push(1n + 2 * 3); } catch (e) { r.push(e.constructor.name); }
            var big = 32767; big = big + 1;
            r.push(big, -1 + 1, 1 / (-1 * 0 + -0));
            console.log(r.join());
            """);
        Assert.Equal("-Infinity,33,123,3.75,7,bca,0.30000000000000004,20,TypeError,32768,0,-Infinity", output);
    }

    [Fact]
    public void RopesAreFlattenedForEveryRead()
    {
        var output = Run("""
            function build(n) {
              var s = '';
              for (var i = 0; i < n; i++) { s += 'ab'; }
              return s;
            }
            function check() {
              var s = 'x';
              for (var i = 0; i < 500; i++) { s += i % 10; }
              var copy = s;
              s += 'tail';
              let t = '';
              for (let j = 0; j < 300; j++) { t += 'cd'; }
              var read = function () { return s.length; };
              return [
                s.length, copy.length, s.charAt(0), s.charAt(10), s.charCodeAt(1), s.slice(-4), read(),
                s === copy + 'tail', copy < s, s > copy, typeof s, t.length, t.indexOf('dc'), t === 'cd'.repeat(300),
                build(1000) === 'ab'.repeat(1000), JSON.stringify(build(200)).length, [s].join().length,
              ].join();
            }
            console.log(check());
            function args(a) { a += 'z'.repeat(300); a += '!'; return arguments[0].length; }
            console.log(args('y'));
            function viaObject() { var s = ''; for (var i = 0; i < 300; i++) { s += { toString: function () { return 'o'; } }; } return s.length; }
            console.log(viaObject());
            """);
        Assert.Equal("505,501,x,9,48,tail,505,true,true,true,string,600,1,true,true,402,505\n302\n300", output);
    }

    [Fact]
    public void ArithmeticTreesAndAppendsResumeAcrossAwaitAndYield()
    {
        Run("""
            async function f(x) { var s = ''; for (var i = 0; i < 300; i++) { s += await ('a' + i % 10); } return (await x) * 2 + (await 3) - 1 + s.length; }
            f(5).then(function (v) { console.log('async ' + v); });
            function* g() { var t = ''; for (let i = 0; i < 300; i++) { t += yield i; } return 1 + (yield 'x') * (yield 'y') + t.length; }
            var it = g(), n = it.next();
            while (!n.done) { n = it.next(typeof n.value === 'number' ? 'b' : 4); }
            console.log('generator ' + n.value);
            """);
        _host.RunEventLoop(_realm);
        Assert.Equal("generator 317\nasync 612", string.Join("\n", _host.Lines));
    }

    [Fact]
    public void ObjectsUsedAsHashMapsKeepTheShapeTreeBounded()
    {
        // A new property by a computed key means dictionary mode: no shape per key.
        var output = Run("""
            var last;
            for (var i = 0; i < 20000; i++) { var m = {}; m['id' + i] = i; last = m; }
            var fixed = {}; fixed['name'] = 1; fixed.other = 2;
            var updated = { a: 1 }; var key = 'a'; updated[key] = 2;
            globalThis.maps = [last, fixed, updated];
            console.log(last.id19999 + ' ' + fixed.name + ' ' + updated.a);
            """);
        Assert.Equal("19999 1 2", output);
        var maps = (JsArray)Operations.Get(((Realm)_realm).GlobalObject, "maps");
        Assert.Null(((JsObject)maps.Items[0]).Shape);
        Assert.NotNull(((JsObject)maps.Items[1]).Shape);
        Assert.NotNull(((JsObject)maps.Items[2]).Shape);

        // Shapes made through ever new keys and no longer used are collected, and their transitions pruned.
        var parentKey = "hash-map-parent-" + Guid.NewGuid();
        var parent = Shape.Root.Add(parentKey);
        for (var batch = 0; batch < 20; batch++)
        {
            MakeDeadObjects(parentKey, batch);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Same(parent, Shape.Root.Add(parentKey));
        Assert.True(parent.TransitionCount < 3000, $"{parent.TransitionCount} transitions after 20000 keys");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void MakeDeadObjects(string parentKey, int batch)
    {
        for (var i = 0; i < 1000; i++)
        {
            var o = new JsObject(null);
            o.DefineOwn(parentKey, new PropertySlot(0.0, PropertyFlags.All));
            o.DefineOwn("k" + batch + "-" + i, new PropertySlot((double)i, PropertyFlags.All));
        }
    }

    [Fact]
    public void ShapesAndCacheEntriesDoNotKeepDeadObjectsAlive()
    {
        var (shape, prototype, cache) = MakeShapeAndCache();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(shape.TryGetTarget(out _));
        Assert.False(prototype.TryGetTarget(out _));

        // The entry of the collected prototype never hits again: another prototype of the same shape reads its own value.
        var other = new JsObject(null);
        other.DefineOwn("m", new PropertySlot("other", PropertyFlags.All));
        Assert.Equal("other", cache.Get(new JsObject(other)));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference<Shape>, WeakReference<JsObject>, PropertyCache) MakeShapeAndCache()
    {
        var o = new JsObject(null);
        o.DefineOwn("dead-" + Guid.NewGuid(), new PropertySlot(0.0, PropertyFlags.All));
        var prototype = new JsObject(null);
        prototype.DefineOwn("m", new PropertySlot("first", PropertyFlags.All));
        var cache = new PropertyCache("m");
        Assert.Equal("first", cache.Get(new JsObject(prototype)));
        Assert.Single(cache.Entries);
        return (new WeakReference<Shape>(o.Shape!), new WeakReference<JsObject>(prototype), cache);
    }

    [Fact]
    public void APolymorphicSiteStaysPolymorphicAfterTheEpochMoves()
    {
        var prototype = new JsObject(null);
        prototype.DefineOwn("m", new PropertySlot("method", PropertyFlags.All));
        var receivers = Enumerable.Range(0, PropertyCache.MaxEntries).Select(i =>
        {
            var o = new JsObject(prototype);
            o.DefineOwn("own" + i + "-" + Guid.NewGuid(), new PropertySlot(0.0, PropertyFlags.All));
            return o;
        }).ToList();
        var cache = new PropertyCache("m");
        receivers.ForEach(o => Assert.Equal("method", cache.Get(o)));
        Assert.Equal(PropertyCache.MaxEntries, cache.Entries.Length);

        // Another prototype changes somewhere (as defining a class does): the stale entries are replaced, not counted.
        Shape.Invalidate();
        receivers.ForEach(o => Assert.Equal("method", cache.Get(o)));
        Assert.False(cache.Megamorphic);
        Assert.Equal(PropertyCache.MaxEntries, cache.Entries.Length);
    }

    [Fact]
    public void AFifthShapeMakesASiteMegamorphicAndItStillReadsTheRightValues()
    {
        var prototype = new JsObject(null);
        prototype.DefineOwn("inherited", new PropertySlot("from prototype", PropertyFlags.All));
        var receivers = Enumerable.Range(0, PropertyCache.MaxEntries + 2).Select(i =>
        {
            var o = new JsObject(prototype);
            o.DefineOwn("shape" + i + "-" + Guid.NewGuid(), new PropertySlot(0.0, PropertyFlags.All));
            o.DefineOwn("v", new PropertySlot((double)i, PropertyFlags.All));
            return o;
        }).ToList();
        Assert.All(receivers, o => Assert.NotNull(o.Shape));
        var own = new PropertyCache("v");
        var inherited = new PropertyCache("inherited");
        for (var i = 0; i < PropertyCache.MaxEntries; i++)
        {
            Assert.Equal((double)i, own.Get(receivers[i]));
            Assert.Equal("from prototype", inherited.Get(receivers[i]));
        }

        Assert.False(own.Megamorphic);
        Assert.Equal(PropertyCache.MaxEntries, own.Entries.Length);

        // The fifth shape: megamorphic for good, no entries, the plain lookup gives the same values for every receiver.
        Assert.Equal((double)PropertyCache.MaxEntries, own.Get(receivers[PropertyCache.MaxEntries]));
        Assert.Equal("from prototype", inherited.Get(receivers[PropertyCache.MaxEntries]));
        Assert.True(own.Megamorphic);
        Assert.True(inherited.Megamorphic);
        Assert.Empty(own.Entries);
        for (var i = 0; i < receivers.Count; i++)
        {
            Assert.Equal((double)i, own.Get(receivers[i]));
            Assert.Equal("from prototype", inherited.Get(receivers[i]));
        }

        // Writes at a megamorphic site still write.
        var setter = new PropertyCache("v");
        for (var i = 0; i < receivers.Count; i++)
        {
            setter.Set(receivers[i], (double)(i * 10), strict: true);
        }

        Assert.True(setter.Megamorphic);
        Assert.Equal(50.0, receivers[5].GetOwn("v")!.Value);
    }
}
