using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Contracts.Tests.Script;

/// <summary>
/// Script.Jint's memory limit (#1450): it counts the memory a script holds, not what it allocated, so an endless allocation
/// stops and churn far over the budget does not. The class runs alone: the held memory is a whole-process figure.
/// </summary>
[Collection(nameof(JintMemoryLimitTests))]
public sealed class JintMemoryLimitTests
{
    private const string Url = "https://example.test/memory.js";

    [Fact]
    public void An_endless_allocation_stops_at_the_memory_limit_and_the_realm_stays_usable()
    {
        using var realm = Realm(64L * 1024 * 1024);

        GC.Collect();
        var endless = realm.Evaluate(new ScriptSource("var kept = []; for (;;) { kept.push({ n: kept.length, s: 'item ' + kept.length }); }", Url));

        Assert.Equal(ScriptErrorKind.Limit, endless.Error?.Kind);
        Assert.Equal("The script used more memory than allowed and was stopped.", endless.Error!.Message);
        Assert.True(realm.Evaluate(new ScriptSource("kept = null;", Url)).Succeeded);
    }

    [Fact]
    public void An_endless_allocation_of_large_blocks_stops_near_the_budget()
    {
        // One statement a block: the limit checks before every statement, so it stops within a block or two of the budget.
        const long budget = 64L * 1024 * 1024;
        var host = new ScriptEngineContract.RecordingHost();
        using var realm = Realm(budget, host);

        GC.Collect();
        var endless = realm.Evaluate(new ScriptSource("var blocks = []; for (;;) blocks.push(new Uint8Array(16 * 1024 * 1024));", Url));
        realm.Evaluate(new ScriptSource("console.log(blocks.length);", Url));

        Assert.Equal(ScriptErrorKind.Limit, endless.Error?.Kind);
        var kept = int.Parse(host.Console.Single().Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture) * 16L * 1024 * 1024;
        Assert.InRange(kept, budget * 3 / 4, budget + 3 * 16L * 1024 * 1024);
        Assert.True(realm.Evaluate(new ScriptSource("blocks = null;", Url)).Succeeded);
    }

    [Fact]
    public void Short_lived_allocations_far_over_the_budget_do_not_stop()
    {
        using var realm = Realm(32L * 1024 * 1024);

        var before = GC.GetAllocatedBytesForCurrentThread();
        // Several times the budget in objects, arrays and strings that die at once: Jint's own limit counted them all.
        var result = realm.Evaluate(new ScriptSource(
            """
            var sum = 0;
            for (let i = 0; i < 300000; i++) { const o = { a: i, b: [i, i + 1], c: 'item ' + i }; sum += o.b.length; }
            sum;
            """, Url));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.True(allocated > 3 * 32L * 1024 * 1024, $"Only {allocated} bytes allocated.");
    }

    private static IScriptRealm Realm(long budget, ScriptEngineContract.RecordingHost? host = null) => new JintScriptEngine().CreateRealm(
        new ScriptRealmOptions(Url, host ?? new ScriptEngineContract.RecordingHost())
        {
            Limits = new ScriptLimits { MaxMemoryBytes = budget, Timeout = TimeSpan.FromSeconds(60) },
        });
}

[CollectionDefinition(nameof(JintMemoryLimitTests), DisableParallelization = true)]
public sealed class JintMemoryLimitTestsRunAlone;
