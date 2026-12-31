namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Error.prototype.stack as an accessor (#1585): the getter's text stays what the console shows, the setter makes an own data property.</summary>
public sealed class ErrorStackAccessorTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ErrorStackAccessorTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void StackIsAnAccessorOnErrorPrototypeAndNotOnInstances()
    {
        var output = Run("""
            var d = Object.getOwnPropertyDescriptor(Error.prototype, 'stack');
            var e = new TypeError('t');
            console.log(typeof d.get, typeof d.set, d.get.name, d.set.name, d.get.length, d.set.length, d.enumerable, d.configurable,
              Object.hasOwn(e, 'stack'), Object.getOwnPropertyNames(e).join(), Object.hasOwn(TypeError.prototype, 'stack'), JSON.stringify(e));
            """);
        Assert.Equal("function function get stack set stack 0 1 false true false message false {}", output);
    }

    [Fact]
    public void TheGetterKeepsTheTextOfConsoleAndDebugger()
    {
        var output = Run("""
            function inner() { return new Error('boom'); }
            var e = inner();
            var get = Object.getOwnPropertyDescriptor(Error.prototype, 'stack').get;
            console.log(e.stack === get.call(e), e.stack.split('\n')[0], e.stack.split('\n')[1].trim().startsWith('at inner'),
              get.call({}), get.call(Error.prototype), get.call(Object.create(Error.prototype)), get.call(new AggregateError([], 'agg')));
            try { get.call(1); } catch (x) { console.log(x instanceof TypeError); }
            """);
        Assert.Equal("true Error: boom true undefined undefined undefined AggregateError: agg\ntrue", output);
    }

    [Fact]
    public void TheSetterMakesAnOwnDataPropertyAndRejectsWhatTheProposalRejects()
    {
        var output = Run("""
            var set = Object.getOwnPropertyDescriptor(Error.prototype, 'stack').set;
            var e = new RangeError('r');
            e.stack = 'mine';
            var d = Object.getOwnPropertyDescriptor(e, 'stack');
            var log = [d.value, d.writable, d.enumerable, d.configurable, e.stack];
            function throws(f) { try { f(); return 'no'; } catch (x) { return x.constructor.name; } }
            log.push(throws(() => { new Error('n').stack = 1; }), throws(() => set.call(Error.prototype, 's')), throws(() => set.call(5, 's')),
              throws(() => set.call(Object.freeze(new Error('f')), 's')), throws(() => set.call(e)));
            delete e.stack;
            log.push(e.stack.split('\n')[0]);
            console.log(log.join('|'));
            """);
        Assert.Equal("mine|true|true|true|mine|TypeError|TypeError|TypeError|TypeError|TypeError|RangeError: r", output);
    }

    [Fact]
    public void AnUncaughtErrorReportsItsFrames()
    {
        var result = _realm.Evaluate(new ScriptSource("function f() { throw new Error('x'); }\nf();", "report.js"));
        Assert.False(result.Succeeded);
        Assert.Equal("Error: x", result.Error!.Message);
        Assert.StartsWith("at f (report.js:1:", result.Error.Stack!.TrimStart());
    }
}
