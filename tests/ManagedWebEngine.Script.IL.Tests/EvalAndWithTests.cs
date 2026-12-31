namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Direct and indirect eval, with and the dynamic mode of the compiler (#1417).</summary>
public sealed class EvalAndWithTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public EvalAndWithTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void DirectEvalInASloppyFunctionReadsAndDeclaresVariables()
    {
        var output = Run("""
            var x = 'global';
            function f(a) {
              var local = 10;
              var read = eval('local + a');
              eval('var x = "leaked"; function g() { return x + local; }');
              eval('local = 20');
              return [read, x, g(), local, typeof arguments, eval('1; if (true) { 2; }'), eval('this === globalThis')].join(' ');
            }
            console.log(f(5), x);
            """);
        Assert.Equal("15 leaked leaked20 20 object 2 true global", output);
    }

    [Fact]
    public void DirectEvalInStrictCodeKeepsItsOwnVariables()
    {
        var output = Run("""
            function f() {
              'use strict';
              var v = 1;
              eval('var inner = 2; v = v + inner; function h() {}');
              return [v, typeof inner, typeof h].join(' ');
            }
            function g() { return eval('"use strict"; var own = 3; own') + ' ' + typeof own; }
            console.log(f(), g());
            """);
        Assert.Equal("3 undefined undefined 3 undefined", output);
    }

    [Fact]
    public void EvalErrorsAndConflictsAreThrownInScript()
    {
        var output = Run("""
            var results = [];
            try { eval('var = ;'); } catch (e) { results.push(e instanceof SyntaxError); }
            function f() { let taken = 1; try { eval('var taken;'); } catch (e) { results.push(e instanceof SyntaxError); } }
            f();
            results.push(eval(42), eval(), eval('delete leaked'));
            eval('var leaked = 1');
            results.push(eval('delete leaked'), typeof leaked);
            console.log(results.join(' '));
            """);
        Assert.Equal("true true 42  true true undefined", output);
    }

    [Fact]
    public void IndirectEvalRunsInTheGlobalScope()
    {
        var output = Run("""
            var where = 'global';
            function f() {
              var where = 'local';
              var indirect = eval;
              var a = indirect('where');
              var b = (0, eval)('var fromIndirect = 1; where');
              return a + ' ' + b;
            }
            console.log(f(), fromIndirect, globalThis.eval === eval);
            """);
        Assert.Equal("global global 1 true", output);
    }

    [Fact]
    public void WithResolvesNamesOnTheObjectWithGetters()
    {
        var output = Run("""
            var reads = 0, outer = 'outer';
            var target = { get value() { reads++; return 'got'; }, set value(v) { this.stored = v; }, method: function () { return this === target; } };
            var seen;
            with (target) {
              seen = [value, outer, method(), typeof missing];
              value = 'set';
              var declared = 'var';
            }
            function inside(o) { with (o) { return function () { return name; }; } }
            console.log(seen.join(' '), reads, target.stored, declared, inside({ name: 'closure' })());
            """);
        Assert.Equal("got outer true undefined 1 set var closure", output);
        Assert.Equal("TypeError", _realm.Evaluate(new ScriptSource("with (null) {}", "null.js")).Error?.Name);
        Assert.Equal(ScriptErrorKind.Syntax, _realm.Evaluate(new ScriptSource("'use strict'; with ({}) {}", "strict.js")).Error?.Kind);
    }

    [Fact]
    public void EvalIsRefusedWhenTheHostRefusesStringCompilation()
    {
        _host.StringCompilationRefusal = "Refused to evaluate a string as JavaScript because 'unsafe-eval' is not an allowed source of script";
        var output = Run("""
            var errors = [];
            try { eval('1'); } catch (e) { errors.push(e instanceof EvalError, e.message.indexOf('unsafe-eval') > 0); }
            try { (0, eval)('1'); } catch (e) { errors.push(e.name); }
            console.log(errors.join(' '), eval(7));
            """);
        Assert.Equal("true true EvalError 7", output);
    }

    [Fact]
    public void SloppyModeAnnexBRules()
    {
        var output = Run("""
            function mapped(a, b) { arguments[0] = 'changed'; b = 'param'; return [a, arguments[1], arguments.length].join(' '); }
            function unmapped(a) { 'use strict'; arguments[0] = 'changed'; return a; }
            function deleted(a) { delete arguments[0]; arguments[0] = 'new'; return a; }
            function inBlock() { var before = typeof helper; if (true) { function helper() { return 'block'; } } return before + ' ' + helper(); }
            { function globalFromBlock() { return 'global'; } }
            console.log(mapped('a', 'b'), unmapped('a'), deleted('a'), inBlock(), globalFromBlock());
            """);
        Assert.Equal("changed param 2 a a undefined block global", output);
    }

    [Fact]
    public void FunctionsWithoutEvalOrWithKeepTheirFastCode()
    {
        Run("""
            var x = 1;
            function fast(a) { var b = a + 1; return function () { return b + x; }; }
            function slow() { var y = 2; eval(''); return y + x; }
            function withObject(o) { with (o) { return z; } }
            function strictEval() { 'use strict'; var y = 1; eval(''); return y + x; }
            fast(1)(); slow(); withObject({ z: 1 }); strictEval();
            """);
        var global = ((Realm)_realm).GlobalObject;
        bool Dynamic(string name) => ((ScriptFunctionObject)global.GetOwn(name)!.Value).Template.UsesDynamicLookups;
        Assert.False(Dynamic("fast"));
        Assert.False(Dynamic("strictEval"));
        Assert.True(Dynamic("slow"));
        Assert.True(Dynamic("withObject"));
    }

    [Fact]
    public void WithHonoursSymbolUnscopables()
    {
        var output = Run("""
            var values = 'outer', keys = 'outer', own = 'outer';
            var target = { own: 'object', blocked: 'object', [Symbol.unscopables]: { own: false, blocked: true } };
            var blocked = 'outer';
            with ([1, 2]) { console.log(values + ',' + keys + ',' + length); }
            with (target) { console.log(own + ',' + blocked); blocked = 'set'; }
            console.log(blocked + ',' + target.blocked);
            var env = { binding: 0, get [Symbol.unscopables]() { delete env.binding; return null; } };
            with (env) { try { (function () { 'use strict'; return binding; })(); } catch (e) { console.log(e.name); } }
            """);
        Assert.Equal("outer,outer,2\nobject,outer\nset,object\nReferenceError", output);
    }

    [Fact]
    public void A_binding_scripts_outer_function_is_interpreted_and_the_functions_it_defines_are_compiled()
    {
        // #1590: the outer function of a binding script runs once per realm, so it is interpreted (RunsOnce) rather than
        // compiled to machine code; what it defines, its loops and closures included, runs as usual.
        var realm = (Realm)_realm;
        var outer = (ScriptFunctionObject)realm.RunBindingScript("""
            (function setUp(base) {
              let total = 0;
              for (let i = 0; i < 4; i++) { total += i; }
              globalThis.helper = function (n) { let sum = base + total; for (let i = 0; i < n; i++) { sum += i; } return sum; };
              try { throw new TypeError('caught'); } catch (e) { globalThis.caught = e.message; } finally { total++; }
              return setUp;
            })
            """, "managedwebengine:test-bindings", [100.0]);

        Assert.Equal("113 caught", Run("console.log(helper(4), caught);"));
        Assert.True(outer.Template.RunsOnce);
        Assert.False(((ScriptFunctionObject)realm.GlobalObject.GetOwn("helper")!.Value).Template.RunsOnce);
    }
}
