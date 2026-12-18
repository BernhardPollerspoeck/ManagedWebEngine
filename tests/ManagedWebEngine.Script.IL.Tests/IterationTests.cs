namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Symbols, the iterator protocol, for-of, spread, destructuring and rest (#1406), run through the contract.</summary>
public sealed class IterationTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public IterationTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    private string? ErrorName(string script) => _realm.Evaluate(new ScriptSource(script, "error.js")).Error?.Name;

    /// <summary>An iterator over 1, 2, 3 that logs its return() calls; <c>log</c> collects what happened.</summary>
    private const string Counting = """
        var log = [];
        function counting(limit) {
          var i = 0;
          var iterator = {
            next() { i++; return { value: i, done: i > limit }; },
            return() { log.push('return'); return {}; },
          };
          var iterable = {};
          iterable[Symbol.iterator] = function () { return iterator; };
          return iterable;
        }
        """;

    [Fact]
    public void SymbolsAreAPrimitiveWithTheirOwnKeys()
    {
        var output = Run("""
            var s = Symbol('tag'), t = Symbol('tag');
            var o = { a: 1, [s]: 2 };
            o[t] = 3; o.b = 4;
            Object.defineProperty(o, Symbol.for('hidden'), { value: 5 });
            console.log(typeof s, s === t, s.toString(), s.description, String(s), Symbol().description,
              o[s], o[t], Object.keys(o).join(), Object.getOwnPropertySymbols(o).length, s in o, o.hasOwnProperty(t),
              Symbol.for('k') === Symbol.for('k'), Symbol.keyFor(Symbol.for('k')), Symbol.keyFor(s),
              Object(s) instanceof Symbol, Object(s) == s, typeof Symbol.iterator, Symbol.iterator.toString());
            """);
        Assert.Equal("symbol false Symbol(tag) tag Symbol(tag) undefined 2 3 a,b 3 true true true k undefined true true symbol Symbol(Symbol.iterator)", output);
        Assert.Equal("[tag] get [tag] computed", Run("""
            var named = { [s]() {}, get [t]() { return 1; }, ['comp' + 'uted']: () => 0 };
            console.log(named[s].name, Object.getOwnPropertyDescriptor(named, t).get.name, named.computed.name);
            """).Split('\n')[^1]);
        Assert.Equal("TypeError", ErrorName("Symbol() + '';"));
        Assert.Equal("TypeError", ErrorName("`${Symbol()}`;"));
        Assert.Equal("TypeError", ErrorName("+Symbol();"));
        Assert.Equal("TypeError", ErrorName("new Symbol();"));
    }

    [Fact]
    public void WellKnownSymbolsHookIntoTheLanguage()
    {
        var output = Run("""
            var money = { [Symbol.toPrimitive](hint) { return hint === 'number' ? 42 : 'money:' + hint; } };
            var tagged = { [Symbol.toStringTag]: 'Tagged' };
            var even = { [Symbol.hasInstance](v) { return v % 2 === 0; } };
            function F() {}
            var bound = F.bind(null);
            console.log(+money, `${money}`, money + '', Object.prototype.toString.call(tagged),
              Object.prototype.toString.call(Symbol()), 2 instanceof even, 3 instanceof even, new F() instanceof bound,
              Object.prototype.toString.call([][Symbol.iterator]()));
            """);
        Assert.Equal("42 money:string money:default [object Tagged] [object Symbol] true false true [object Array Iterator]", output);
        Assert.Equal("TypeError", ErrorName("var bad = { [Symbol.toPrimitive]() { return {}; } }; bad + 1;"));
    }

    [Fact]
    public void ForOfWalksArraysStringsArgumentsAndIterables()
    {
        var output = Run(Counting + """
            var out = [];
            for (var x of [1, , 3]) { out.push(x); }
            for (let c of 'a😀b') { out.push(c.length); }
            (function () { for (const a of arguments) { out.push(a); } })('p', 'q');
            for (var [k, v] of [['x', 1], ['y', 2]].entries()) { out.push(k + v[0]); }
            for (var n of counting(3)) { out.push(n); }
            var fns = [];
            for (let i of [1, 2]) { fns.push(() => i); }
            var target = {};
            for (target.last of [7, 8]) { }
            outer: for (var a of [1, 2]) { for (var b of [1, 2]) { if (b === 2) { continue outer; } out.push(a + '' + b); } }
            console.log(out.join(), fns.map(f => f()).join(), target.last, log.length);
            """);
        Assert.Equal("1,,3,1,2,1,p,q,0x,1y,1,2,3,11,21 1,2 8 0", output);
        Assert.Equal("TypeError", ErrorName("for (var x of {}) { }"));
        Assert.Equal("ReferenceError", ErrorName("for (let z of [z]) { }"));
    }

    [Fact]
    public void ForOfClosesTheIteratorOnBreakReturnAndThrow()
    {
        var output = Run(Counting + """
            for (var x of counting(5)) { if (x === 2) { break; } }
            function first() { for (var y of counting(5)) { return y; } }
            first();
            try { for (var z of counting(5)) { throw new Error('boom'); } } catch (e) { log.push(e.message); }
            outer: for (var a of [1]) { for (var b of counting(5)) { continue outer; } }
            for (var done of counting(2)) { }
            console.log(log.join());
            """);
        Assert.Equal("return,return,return,boom,return", output);
        // The thrown value wins over an error of return().
        Assert.Equal("first", Run("""
            var it = { [Symbol.iterator]() { return { next() { return { done: false }; }, return() { throw 'second'; } }; } };
            try { for (var q of it) { throw 'first'; } } catch (e) { console.log(e); }
            """).Split('\n')[^1]);
    }

    [Fact]
    public void SpreadInArraysCallsNewAndObjects()
    {
        var output = Run(Counting + """
            function sum() { var s = 0; for (var v of arguments) { s += v; } return s; }
            function Pair(a, b) { this.a = a; this.b = b; }
            var p = new Pair(...'xy');
            var copy = { ...{ a: 1, b: 2 }, b: 3, ...null, ...'hi' };
            var sym = Symbol('s');
            var withSymbol = { ...{ [sym]: 9 } };
            console.log([0, ...[1, 2], ...counting(2), 5].join(), sum(1, ...[2, 3], ...counting(1)), p.a + p.b,
              JSON_like(copy), withSymbol[sym], [...'ab'].length, Math.max(...[4, 9, 2]));
            function JSON_like(o) { return Object.keys(o).map(k => k + '=' + o[k]).join('&'); }
            """);
        Assert.Equal("0,1,2,1,2,5 7 xy 0=h&1=i&a=1&b=3 9 2 9", output);
        Assert.Equal("TypeError", ErrorName("[...123];"));
        // A String object has its characters as own enumerable properties, so an object spread copies them.
        Assert.Equal("0=a&1=b 0,1,length", Run("""
            var wrapped = { ...new String('ab') };
            console.log(Object.keys(wrapped).map(k => k + '=' + wrapped[k]).join('&'), Object.getOwnPropertyNames('ab').join());
            """).Split('\n')[^1]);
    }

    [Fact]
    public void DestructuringBindingsWithDefaultsHolesNestingAndRest()
    {
        var output = Run("""
            var [a, , b = 10, ...rest] = [1, 2, undefined, 4, 5];
            let { x, y: { z = 'dz' } = {}, ['comp' + 'uted']: c, ...others } = { x: 1, computed: 'c', p: 1, q: 2 };
            const [[deep], { inner }] = [['d'], { inner: 'i' }];
            var { length } = 'four';
            var named = function () {};
            var { fn = function () {} } = {};
            console.log(a, b, rest.join(), x, z, c, Object.keys(others).join(), deep, inner, length, fn.name);
            """);
        Assert.Equal("1 10 4,5 1 dz c p,q d i 4 fn", output);
        Assert.Equal("TypeError", ErrorName("var { a } = null;"));
        Assert.Equal("TypeError", ErrorName("var [a] = {};"));
        Assert.Equal("ReferenceError", ErrorName("let [m = n, n] = [];"));
    }

    [Fact]
    public void DestructuringClosesTheIteratorOnlyWhenItIsNotDone()
    {
        var output = Run(Counting + """
            var [one] = counting(3);
            var [p, q, r] = counting(2);
            var [...all] = counting(2);
            try { var [s = (() => { throw 'fail'; })()] = counting(0); } catch (e) { log.push(e); }
            var throwing = { set x(v) { throw 'fail2'; } };
            try { [throwing.x] = counting(5); } catch (e) { log.push(e); }
            console.log(one, p, q, r, all.join(), log.join());
            """);
        Assert.Equal("1 1 2 undefined 1,2 return,fail,return,fail2", output);
    }

    [Fact]
    public void DestructuringAssignmentAndParameters()
    {
        var output = Run("""
            var a, b, o = {};
            [a, b] = [b, a] = [1, 2];
            var result = ({ x: o.x, y: o['y'] = 'dy', ...o.rest } = { x: 'X', extra: 1 });
            [o.first, ...o.others] = 'abc';
            function params([p, q] = [1, 2], { r, s = 's' } = {}, ...more) { return [p, q, r, s, more.length].join(); }
            var arrow = ({ k }, [l]) => k + l;
            console.log(a, b, o.x, o.y, Object.keys(o.rest).join(), result.x, o.first, o.others.join(),
              params(), params([3], { r: 'r' }, 1, 2), arrow({ k: 'k' }, 'l'), params.length, ((x, ...y) => 0).length);
            """);
        Assert.Equal("1 2 X dy extra X a b,c 1,2,,s,0 3,,r,s,2 kl 0 1", output);
        // Parameters with defaults or patterns are in their temporal dead zone until their own initialization.
        Assert.Equal("ReferenceError", ErrorName("function later(a = b, b) {} later();"));
        Assert.Equal("ReferenceError", ErrorName("function laterPattern({ x } = y, y) {} laterPattern();"));
        Assert.Equal("2", Run("function earlier(a, b = a + 1) { return b; } console.log(earlier(1));").Split('\n')[^1]);
        Assert.Equal("caught", Run("try { throw { code: 'caught' }; } catch ({ code }) { console.log(code); }").Split('\n')[^1]);
    }

    [Fact]
    public void BuiltInsTakeIterables()
    {
        var output = Run(Counting + """
            var fromIterable = Array.from(counting(3), v => v * 2);
            var fromLike = Array.from({ length: 2, 0: 'a', 1: 'b' });
            var entries = Object.fromEntries([['a', 1], ['b', 2]]);
            var groups = Object.groupBy([1, 2, 3, 4], v => v % 2 ? 'odd' : 'even');
            var aggregate = new AggregateError(new Set_like(['e1', 'e2']), 'many');
            function Set_like(items) { this[Symbol.iterator] = function () { return items[Symbol.iterator](); }; }
            console.log(fromIterable.join(), fromLike.join(), entries.a + entries.b, groups.odd.join(), groups.even.join(),
              Object.getPrototypeOf(groups), aggregate.errors.join(), aggregate.message, aggregate instanceof Error,
              aggregate.name, [...[5, 6].keys()].join(), Array.from('xyz').join(''), Array.of(7, 8).join());
            """);
        Assert.Equal("2,4,6 a,b 3 1,3 2,4 null e1,e2 many true AggregateError 0,1 xyz 7,8", output);
        Assert.Equal("TypeError", ErrorName("Object.fromEntries([1]);"));
    }
}
