namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The language core of the skeleton: each feature of the ticket's scope, run through the contract.</summary>
public sealed class LanguageTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public LanguageTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    /// <summary>Runs the script and returns what it logged, one line per console.log.</summary>
    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("7 % 3 + 2 ** 10 - 1 / 4", "1024.75")]
    [InlineData("0.1 + 0.2", "0.30000000000000004")]
    [InlineData("1e21 + ' ' + 123e-20 + ' ' + -0 + ' ' + (0/0) + ' ' + (1/0)", "1e+21 1.23e-18 0 NaN Infinity")]
    [InlineData("'a' + 1 + true + null + undefined", "a1truenullundefined")]
    [InlineData("'5' * '2' - true", "9")]
    [InlineData("(5 & 3) + ',' + (5 | 3) + ',' + (5 ^ 3) + ',' + (~5) + ',' + (1 << 4) + ',' + (-16 >> 2) + ',' + (-1 >>> 28)", "1,7,6,-6,16,-4,15")]
    [InlineData("[1 < 2, 'a' < 'b', 2 >= 2, 'x' > 1, null <= 0]", "true,true,true,false,true")]
    [InlineData("[1 == '1', null == undefined, 0 === -0, NaN === NaN, 1 != 2, '' == 0]", "true,true,true,false,true,true")]
    [InlineData("[typeof 1, typeof 'a', typeof true, typeof undefined, typeof null, typeof {}, typeof function () {}, typeof nope]", "number,string,boolean,undefined,object,object,function,undefined")]
    [InlineData("[0 || 'a', 1 && 2, null ?? 'd', 0 ?? 'd', !0, void 0]", "a,2,d,0,true,")]
    [InlineData("true ? 'yes' : 'no'", "yes")]
    [InlineData("['x' in {x: 1}, 'y' in {x: 1}, [] instanceof Array, {} instanceof Array]", "true,false,true,false")]
    [InlineData("`a${1 + 1}b${'c'}`", "a2bc")]
    [InlineData("(function () { var a = [1, [2, 3]]; a.push(a); a[1].push(a); return a.join('-') + '/' + [a, a].join(); })()", "1-2,3,-/1,2,3,,,1,2,3,,")]
    [InlineData("(function () { var p = { a: 1, b: 2 }; var o = Object.create(p); Object.defineProperty(o, 'a', { value: 0, enumerable: false }); o.c = 3; Object.prototype.z = 1; var keys = []; for (var k in o) keys.push(k); for (var k in { toString: 1 }) keys.push(k); for (var k in { b: 1, 2: 1, a: 1, 1: 1 }) keys.push(k); delete Object.prototype.z; return keys.join(''); })()", "cbztoStringz12baz")]
    public void Expressions(string expression, string expected) => Assert.Equal(expected, Run($"console.log(String({expression}));"));

    [Fact]
    public void VarLetConstAndTheTemporalDeadZone()
    {
        Assert.Equal("1 2 3", Run("var a = 1; let b = 2; const c = 3; console.log(a, b, c);"));
        var tdz = _realm.Evaluate(new ScriptSource("{ x; let x = 1; }", "tdz.js"));
        Assert.Equal("ReferenceError", tdz.Error?.Name);
        Assert.Contains("before initialization", tdz.Error!.Message);
        var constant = _realm.Evaluate(new ScriptSource("const k = 1; k = 2;", "const.js"));
        Assert.Equal("TypeError", constant.Error?.Name);
        Assert.Equal("ReferenceError", _realm.Evaluate(new ScriptSource("function f() { return y; let y; } f();", "f.js")).Error?.Name);
    }

    [Fact]
    public void GlobalsLiveAcrossScripts()
    {
        Run("var shared = 1; let lexical = 2; function hoisted() { return shared + lexical; }");
        Assert.Equal("3", Run("console.log(hoisted());"));
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("let lexical = 3;", "again.js")).Error?.Name);
    }

    [Fact]
    public void FunctionsClosuresThisAndArguments()
    {
        var output = Run("""
            function counter() { var n = 0; return function () { return ++n; }; }
            var c = counter(); c(); c();
            var o = { v: 5, get() { return this.v; }, arrow() { return (() => this.v * 2)(); } };
            function args() { return arguments.length + ':' + arguments[1]; }
            var fns = []; for (let i = 0; i < 3; i++) { fns.push(() => i); }
            function Point(x) { this.x = x; }
            Point.prototype.double = function () { return this.x * 2; };
            var rec = function fact(n) { return n <= 1 ? 1 : n * fact(n - 1); };
            function withDefault(a, b = a + 1) { return a + b; }
            console.log(c(), o.get(), o.arrow(), args(1, 2, 3), fns.map(f => f()).join(''), new Point(4).double(), rec(5), withDefault(1), counter.name, counter.length);
            """);
        Assert.Equal("3 5 10 3:2 012 8 120 3 counter 0", output);
    }

    [Fact]
    public void ObjectsAndArrays()
    {
        var output = Run("""
            var key = 'dyn';
            var o = { a: 1, 'b c': 2, [key + 1]: 3, get g() { return this.a + 10; }, set g(v) { this.a = v; } };
            o.g = 5; o.e = 7; delete o['b c'];
            var arr = [1, 2, 3]; arr.push(4); arr[6] = 7; var popped = arr.pop();
            console.log(o.a, o.g, o.dyn1, 'b c' in o, Object.keys(o).join('|'), arr.length, popped, arr.indexOf(3), [1, , 3].length, Array.isArray(arr));
            """);
        Assert.Equal("5 15 3 false a|dyn1|g|e 6 7 2 3 true", output);
    }

    [Fact]
    public void ControlFlow()
    {
        var output = Run("""
            var out = [];
            for (var i = 0; i < 5; i++) { if (i === 1) continue; if (i === 4) break; out.push(i); }
            var j = 0; while (j < 3) { j++; } do { j += 10; } while (j < 5);
            outer: for (var a = 0; a < 3; a++) { for (var b = 0; b < 3; b++) { if (b === 1) continue outer; if (a === 2) break outer; out.push(a + '' + b); } }
            function sw(x) { switch (x) { case 1: return 'one'; case 2: case 3: return 'two-three'; default: return 'other'; } }
            var fall = ''; switch (1) { case 1: fall += 'a'; case 2: fall += 'b'; break; case 3: fall += 'c'; }
            block: { out.push('in'); break block; out.push('never'); }
            var keys = []; for (var k in { p: 1, q: 2 }) { keys.push(k); }
            var x = 'outer'; switch (x) { case 'outer': let x = 'inner'; out.push(x); }
            console.log(out.join(','), j, sw(1), sw(3), sw(9), fall, keys.join(''));
            """);
        Assert.Equal("0,2,3,00,10,in,inner 13 one two-three other ab pq", output);
    }

    [Fact]
    public void ExceptionsAndErrorConstructors()
    {
        var output = Run("""
            var log = [];
            try { throw new TypeError('bad'); } catch (e) { log.push(e.name + ':' + e.message + ':' + (e instanceof TypeError) + ':' + (e instanceof Error)); } finally { log.push('finally'); }
            try { null.x; } catch (e) { log.push(e.constructor === TypeError); }
            try { notDefined; } catch (e) { log.push(e.name); }
            function f() { try { return 'try'; } finally { log.push('cleanup'); } }
            log.push(f());
            try { throw 42; } catch (v) { log.push(v); }
            log.push(String(new RangeError('r')), Object.prototype.toString.call(new Error()));
            console.log(log.join('|'));
            """);
        Assert.Equal("TypeError:bad:true:true|finally|true|ReferenceError|cleanup|try|42|RangeError: r|[object Error]", output);
        var uncaught = _realm.Evaluate(new ScriptSource("throw new RangeError('out');", "throw.js"));
        Assert.Equal(ScriptErrorKind.Runtime, uncaught.Error?.Kind);
        Assert.Equal("RangeError: out", uncaught.Error?.Message);
        Assert.Equal("RangeError", uncaught.Error?.Name);
    }

    [Fact]
    public void StandardLibrary()
    {
        var output = Run("""
            var proto = { greet: function () { return 'hi ' + this.n; } };
            var o = Object.create(proto); o.n = 'x';
            Object.defineProperty(o, 'fixed', { value: 1, writable: false, enumerable: false });
            o.fixed = 2;
            var d = Object.getOwnPropertyDescriptor(o, 'fixed');
            function add(a, b) { return this.base + a + b; }
            var bound = add.bind({ base: 1 }, 2);
            console.log(o.greet(), Object.getPrototypeOf(o) === proto, o.fixed, d.writable, d.enumerable, d.configurable,
              add.call({ base: 10 }, 1, 2), add.apply({ base: 20 }, [1, 2]), bound(3),
              [1, 2, 3].join('-'), 'hello'.length, 'hello'.charAt(1), 'hello'.indexOf('l'), 'hello'.slice(1, -1),
              Math.max(1, 5, 3), Math.floor(2.7), Math.abs(-3), Math.min(), Number('0x10'), parseInt('42px'));
            """);
        Assert.Equal("hi x true 1 false false false 13 23 6 1-2-3 5 e 2 ell 5 2 3 Infinity 16 42", output);
        // A prototype cycle is refused, so no lookup can walk a chain forever.
        var cycle = _realm.Evaluate(new ScriptSource("var a = {}, b = Object.create(a); Object.setPrototypeOf(a, b);", "cycle.js"));
        Assert.Equal("TypeError", cycle.Error?.Name);
    }

    [Fact]
    public void UnsupportedSyntaxFailsWithAClearSyntaxError()
    {
        foreach (var script in Array.Empty<string>())
        {
            var result = _realm.Evaluate(new ScriptSource(script, "unsupported.js"));
            Assert.Equal(ScriptErrorKind.Syntax, result.Error?.Kind);
            Assert.Equal("SyntaxError", result.Error?.Name);
            Assert.Contains("not supported yet", result.Error!.Message);
        }

        Assert.Equal(ScriptErrorKind.Syntax, _realm.Evaluate(new ScriptSource("var = ;", "bad.js")).Error?.Kind);
        Assert.Equal(ScriptErrorKind.Syntax, _realm.EvaluateModule(new ScriptSource("export = ;", "m.js")).Error?.Kind);
        Assert.Equal("1", Run("console.log(1);"));
    }

    [Fact]
    public void ReturnInFinallyOverridesAThrowAndAReturn()
    {
        var output = Run("""
            function f() { try { throw new Error('lost'); } finally { return 'finally'; } }
            function g() { try { return 'try'; } finally { return 'finally'; } }
            function h() { try { throw 1; } catch (e) { return 'catch ' + e; } finally { console.log('h cleanup'); } }
            function k() { try { try { return 'inner'; } finally { console.log('k inner'); } } finally { console.log('k outer'); } }
            function m() { var i = 0; try { return i; } finally { i = 5; } }
            console.log(f(), g(), h(), k(), m());
            """);
        Assert.Equal("h cleanup\nk inner\nk outer\nfinally finally catch 1 inner 0", output);
        // A throw with no jump out of the finally block still reaches the caller after the finally block ran.
        var thrown = _realm.Evaluate(new ScriptSource("try { throw new TypeError('kept'); } finally { console.log('ran'); }", "kept.js"));
        Assert.Equal("TypeError: kept", thrown.Error?.Message);
    }

    [Fact]
    public void BreakAndContinueLeaveThroughFinallyBlocks()
    {
        var output = Run("""
            var log = [];
            outer: {
              try {
                try { log.push('body'); break outer; } finally { log.push('first'); }
              } finally { log.push('second'); }
              log.push('not reached');
            }
            for (var i = 0; i < 3; i++) { try { if (i === 1) continue; log.push('i' + i); } finally { log.push('f' + i); } }
            while (true) { try { throw new Error('x'); } finally { break; } }
            var n = 0;
            do { try { n++; } finally { if (n < 3) continue; break; } } while (true);
            for (;;) { try { } finally { try { break; } finally { log.push('nested'); } } }
            console.log(log.join(','), n);
            """);
        Assert.Equal("body,first,second,i0,f0,f1,i2,f2,nested 3", output);
    }

    [Fact]
    public void The_two_Jint_bugs_of_recaptchas_anchor_frame_do_not_occur()
    {
        // reCAPTCHA's recaptcha__en.js (#1453) on Jint: a labeled break out of try/finally in a labeled block left the whole
        // function with undefined (Jint 4.6.2 to 4.15.3), and code nested deeper than 256 levels is refused (Jint 4.7 on).
        var deep = string.Concat(Enumerable.Repeat("(", 300)) + "1" + string.Concat(Enumerable.Repeat("+1)", 300));
        var output = Run($$"""
            function f() { var z; a: { try { z = 1; break a; } finally { 0; } z = 'fell through'; } return 'end ' + z; }
            var deep = {{deep}};
            console.log(f(), deep);
            """);
        Assert.Equal("end 1 301", output);
    }

    [Fact]
    public void OptionalChaining()
    {
        var output = Run("""
            var o = { a: { b: 1, f: function () { return this.b; } }, k: 'a', n: null };
            var u;
            var calls = 0;
            function count() { calls++; return 'b'; }
            console.log(o?.a.b, u?.a.b, o.n?.x, o?.[o.k]?.b, u?.[count()], calls, o.a.f?.(), o.a?.f(), o.a.g?.(), u?.a.b.c.d());
            console.log((o?.a).f(), (o.a?.f)(), (o.a?.f)?.(), (o.a?.g)?.(), delete u?.x, delete o?.k, o.k, typeof u?.x, null?.x, o.n ?? 'dflt');
            try { o.n?.x.y; console.log('short'); (o.n?.x).y; } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("1 undefined undefined 1 undefined 0 1 1 undefined undefined\n1 1 1 undefined true true undefined undefined undefined dflt\nshort\nTypeError", output);
    }

    [Fact]
    public void TemplateLiteralsAndTaggedTemplates()
    {
        var output = Run("""
            var o = { toString: function () { return 'obj'; } };
            console.log(`a${1 + 1}b${'c'}${o}${null}${undefined}\u0041\n`.length, `x${o}y`);
            function tag(strings) { return strings; }
            function site() { return tag`one${1}two`; }
            var first = site(), second = site(), other = tag`one${1}two`;
            console.log(first === second, first === other, Object.isExtensible(first), Object.isExtensible(first.raw), Object.getOwnPropertyDescriptor(first, 0).writable,
              Object.getOwnPropertyDescriptor(first, 'raw').enumerable,
              first.length, first.raw.join('|'), Object.keys(first).join(','), Array.isArray(first.raw));
            var cooked = tag`\unicode and \u{41}`;
            console.log(cooked[0], cooked.raw[0]);
            var obj = { name: 'me', m: function (s, v) { return this.name + s[0] + v + s[1]; } };
            console.log(obj.m`<${42}>`, String.raw`a\n${1}b\t`, String.raw({ raw: ['x', 'y', 'z'] }, 1, 2, 3), String.raw({ raw: [] }));
            debugger;
            """);
        Assert.Equal("""
            22 xobjy
            true false false false false false 2 one|two 0,1 true
            undefined \unicode and \u{41}
            me<42> a\n1b\t x1y2z 
            """, output);
    }

    [Fact]
    public void HostFunctionsAndCallbacks()
    {
        ScriptCallback? kept = null;
        _realm.DefineGlobal("keep", new ScriptFunction(arguments =>
        {
            kept = arguments[0] as ScriptCallback;
            return 41;
        }));
        _realm.DefineGlobal("label", "text");
        Run("var got = keep(function (x) { console.log(label, x + got + 1); }); queueMicrotask(function () { console.log('micro'); });");
        Assert.NotNull(kept);
        Assert.True(_realm.Invoke(kept!, [1.0]).Succeeded);
        Assert.True(_realm.Invoke(_host.Microtasks.Dequeue()).Succeeded);
        Assert.Equal("text 43\nmicro", string.Join("\n", _host.Lines));
    }
}
