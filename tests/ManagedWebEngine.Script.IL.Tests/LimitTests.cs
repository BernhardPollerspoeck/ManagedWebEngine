namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The limits: a runaway script stops as a <see cref="ScriptError"/> and the realm stays usable.</summary>
public sealed class LimitTests
{
    private readonly TestHost _host = new();

    private IScriptRealm Realm(ScriptLimits limits) =>
        new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host) { Limits = limits });

    [Fact]
    public void AnEndlessLoopStopsAtTheTimeLimit()
    {
        var realm = Realm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(200) });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = realm.Evaluate(new ScriptSource("for (;;) { try { } finally { } }", "loop.js"));
        Assert.Equal(ScriptErrorKind.Limit, result.Error?.Kind);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        // A catch in the script cannot swallow the limit.
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("try { while (true) {} } catch (e) {}", "catch.js")).Error?.Kind);
        // Nor can a jump out of a finally block, which drops a pending JavaScript exception.
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("function f() { try { while (true) {} } finally { return 1; } } f();", "finally.js")).Error?.Kind);
        Assert.True(realm.Evaluate(new ScriptSource("console.log('still usable');", "next.js")).Succeeded);
        Assert.Equal("still usable", _host.Lines.Single());
    }

    [Fact]
    public void DeepRecursionStopsAtTheRecursionLimit()
    {
        var realm = Realm(new ScriptLimits { MaxRecursionDepth = 100 });
        var result = realm.Evaluate(new ScriptSource("function down(n) { return down(n + 1); } down(0);", "deep.js"));
        Assert.Equal("RangeError", result.Error?.Name);
        Assert.Contains("Maximum call stack size exceeded", result.Error!.Message);
        Assert.True(realm.Evaluate(new ScriptSource("function ok(n) { return n ? ok(n - 1) : 'fine'; } console.log(ok(50));", "next.js")).Succeeded);
        Assert.Equal("fine", _host.Lines.Single());
    }

    [Fact]
    public void TheStatementLimitHolds()
    {
        var realm = Realm(new ScriptLimits { MaxStatements = 1000 });
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("var i = 0; while (true) { i++; }", "count.js")).Error?.Kind);
        // A native loop over a huge length stops too: String.raw with an endless raw length.
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("String.raw({ raw: { length: Infinity } });", "raw.js")).Error?.Kind);
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("String.raw({ raw: { length: 1e9 } }, 1);", "raw2.js")).Error?.Kind);
    }
}
