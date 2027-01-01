namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The limits: a runaway script stops as a <see cref="ScriptError"/> and the realm stays usable. The memory limit estimates
/// from the process's heap, which other threads change too, so these tests run alone.
/// </summary>
[Collection(nameof(LimitTests))]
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
        // Jint's text (#1640): the WPT runner recognises a page stopped at the limit by it.
        Assert.Equal("The script ran longer than the time limit and was stopped.", result.Error?.Message);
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

    [Fact]
    public void AnEndlessArrayOrStringStopsAtTheMemoryLimit()
    {
        const long budget = 128L * 1024 * 1024;
        var realm = Realm(new ScriptLimits { MaxMemoryBytes = budget, Timeout = MemoryTestTimeout });

        // Kept buffers of 1 MB each: the realm stops at about 128 of them. Each script starts on a collected heap: garbage from
        // before a script that is collected while it runs hides as much of its memory (contracts.md 9.102 "limits").
        CollectHeap();
        var buffers = realm.Evaluate(new ScriptSource("var kept = []; for (;;) { kept.push(new ArrayBuffer(1 << 20)); }", "buffers.js"));
        Assert.Equal(ScriptErrorKind.Limit, buffers.Error?.Kind);
        Assert.Equal("The script used more memory than allowed and was stopped.", buffers.Error!.Message);
        AssertNearBudget(realm, "kept.length * (1 << 20)", budget);

        // An endless array of objects and an endless string (two bytes a character) stop too.
        Assert.True(realm.Evaluate(new ScriptSource("kept = null;", "drop.js")).Succeeded);
        CollectHeap();
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("var list = []; for (;;) { list.push({ n: list.length }); }", "array.js")).Error?.Kind);
        Assert.True(realm.Evaluate(new ScriptSource("list = null;", "drop.js")).Succeeded);
        CollectHeap();
        var text = realm.Evaluate(new ScriptSource("var length = 0; (function () { var piece = 'abcdefghijklmnop'.repeat(64), text = ''; while (true) { text += piece; length += piece.length; } })();", "string.js"));
        Assert.Equal("The script used more memory than allowed and was stopped.", text.Error?.Message);
        AssertNearBudget(realm, "length * 2", budget);

        // A single allocation over the budget stops before the memory is taken, and so does a long string.
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("new Uint8Array(256 * 1024 * 1024);", "typed.js")).Error?.Kind);
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("'abcd'.repeat(16 * 1024 * 1024);", "repeat.js")).Error?.Kind);

        Assert.True(realm.Evaluate(new ScriptSource("console.log('still usable');", "next.js")).Succeeded);
        Assert.Equal("still usable", _host.Lines.Last());
    }

    [Fact]
    public void ShortLivedAllocationsFarOverTheBudgetDoNotStop()
    {
        var realm = Realm(new ScriptLimits { MaxMemoryBytes = 16L * 1024 * 1024, Timeout = MemoryTestTimeout });
        // About ten times the budget in objects, arrays and strings that die at once, and in dropped 1 MB buffers.
        var result = realm.Evaluate(new ScriptSource(
            """
            var sum = 0;
            for (let i = 0; i < 1000000; i++) { const o = { a: i, b: [i, i + 1], c: 'item ' + i }; sum += o.b.length; }
            for (let i = 0; i < 200; i++) { sum += new ArrayBuffer(1 << 20).byteLength > 0 ? 1 : 0; }
            console.log(sum);
            """, "churn.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("2000200", _host.Lines.Single());
    }

    /// <summary>
    /// The time limit of the memory tests, as in Script.Jint's memory limit tests: a realm over its budget confirms it with full
    /// collections (up to one per eighth of the budget allocated), which on a busy machine can take longer than the default
    /// 5 s. These tests check the memory limit, so the time limit must not stop them first.
    /// </summary>
    private static readonly TimeSpan MemoryTestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A collected heap: a full collection, the finalizers it queued, and another collection for what they freed. Garbage of
    /// earlier tests in the process (compiled code, other realms) that a finalizer still holds would otherwise be freed while
    /// the script runs and hide as much of its memory (#1453).
    /// </summary>
    private static void CollectHeap()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>What the stopped script kept (an expression of the realm) is the budget within 25 %.</summary>
    private void AssertNearBudget(IScriptRealm realm, string keptBytes, long budget)
    {
        Assert.True(realm.Evaluate(new ScriptSource($"console.log({keptBytes});", "kept.js")).Succeeded);
        var kept = double.Parse(_host.Lines.Last(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(kept, budget * 0.75, budget * 1.25);
    }
}

[CollectionDefinition(nameof(LimitTests), DisableParallelization = true)]
public sealed class LimitTestsRunAlone;
