using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Conformance.Test262.Tests;

/// <summary>The runner against Jint and the vendored harness of tests/data/test262.</summary>
public sealed class Test262RunnerTests
{
    private readonly Test262Runner _runner = new(new JintScriptEngine(), HarnessFolder());

    [Fact]
    public void A_passing_test_passes_and_a_failing_assert_fails()
    {
        Assert.Equal(TestResult.Pass, _runner.Run("/*---\ndescription: ok\n---*/\nassert.sameValue(1 + 1, 2);").Result);

        var failing = _runner.Run("/*---\ndescription: bad\n---*/\nassert.sameValue(1, 2, 'one is not two');");

        Assert.Equal(TestResult.Fail, failing.Result);
        Assert.Contains("one is not two", failing.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_negative_test_passes_only_with_the_expected_error_name()
    {
        const string Parse = "/*---\nnegative:\n  phase: parse\n  type: SyntaxError\n---*/\n$DONOTEVALUATE();\nvar = ;";
        const string Runtime = "/*---\nnegative:\n  phase: runtime\n  type: TypeError\n---*/\nnull.x;";
        const string WrongName = "/*---\nnegative:\n  phase: runtime\n  type: ReferenceError\n---*/\nnull.x;";
        const string NoError = "/*---\nnegative:\n  phase: runtime\n  type: TypeError\n---*/\nvar ok = 1;";
        const string OwnClass = "/*---\nnegative:\n  phase: runtime\n  type: Test262Error\n---*/\nthrow new Test262Error('x');";

        Assert.Equal(TestResult.Pass, _runner.Run(Parse).Result);
        Assert.Equal(TestResult.Pass, _runner.Run(Runtime).Result);
        Assert.Equal(TestResult.Fail, _runner.Run(WrongName).Result);
        Assert.Equal(TestResult.Fail, _runner.Run(NoError).Result);
        Assert.Equal(TestResult.Pass, _runner.Run(OwnClass).Result);
    }

    [Fact]
    public void An_async_test_passes_when_it_calls_done_and_fails_otherwise()
    {
        const string Done = "/*---\nflags: [async]\n---*/\nPromise.resolve(1).then(function () { $DONE(); });";
        const string DoneLater = "/*---\nflags: [async]\n---*/\nsetTimeout(function () { queueMicrotask(function () { $DONE(); }); }, 10);";
        const string DoneWithError = "/*---\nflags: [async]\n---*/\nPromise.reject(new TypeError('nope')).then($DONE, $DONE);";
        const string NeverDone = "/*---\nflags: [async]\n---*/\nvar x = 1;";

        Assert.Equal(TestResult.Pass, _runner.Run(Done).Result);
        Assert.Equal(TestResult.Pass, _runner.Run(DoneLater).Result);
        var failed = _runner.Run(DoneWithError);
        Assert.Equal(TestResult.Fail, failed.Result);
        Assert.Contains("TypeError: nope", failed.Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.Fail, _runner.Run(NeverDone).Result);
    }

    [Fact]
    public void A_default_test_runs_in_both_modes_and_the_flags_pick_one()
    {
        // Assigning to an undeclared name works in non-strict code and throws in strict code.
        const string Undeclared = "undeclared = 1;";

        var both = _runner.Run("/*---\ndescription: both\n---*/\n" + Undeclared);
        Assert.Equal(TestResult.Fail, both.Result);
        Assert.StartsWith("strict:", both.Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.Pass, _runner.Run("/*---\nflags: [noStrict]\n---*/\n" + Undeclared).Result);
        Assert.Equal(TestResult.Fail, _runner.Run("/*---\nflags: [onlyStrict]\n---*/\n" + Undeclared).Result);
        Assert.Equal(TestResult.Pass, _runner.Run("/*---\nflags: [onlyStrict]\n---*/\nassert.sameValue(this, undefined === this ? undefined : this); (function () { assert.sameValue(this, undefined); })();").Result);
    }

    [Fact]
    public void A_raw_test_runs_without_harness_and_without_strict_prefix()
    {
        Assert.Equal(TestResult.Pass, _runner.Run("/*---\nflags: [raw]\n---*/\nif (typeof assert !== 'undefined') throw 1; with ({}) {}").Result);
    }

    [Fact]
    public void Prelude_provides_262_and_print()
    {
        var result = _runner.Run("""
            /*---
            description: $262
            ---*/
            assert.sameValue($262.global, globalThis);
            $262.gc();
            $262.evalScript('var fromEvalScript = 7;');
            assert.sameValue(fromEvalScript, 7);
            assert.throws(SyntaxError, function () { $262.evalScript('var = ;'); });
            var other = $262.createRealm();
            other.evalScript('var onlyThere = 1;');
            assert.sameValue(typeof onlyThere, 'undefined');
            print('printed');
            """);

        Assert.Equal(TestResult.Pass, result.Result);
    }

    [Fact]
    public void Module_agent_and_skipped_features_are_skipped_separately()
    {
        Assert.Equal(TestResult.SkipModule, _runner.Run("/*---\nflags: [module]\n---*/\nexport var x = 1;").Result);
        Assert.Equal(TestResult.SkipAgent, _runner.Run("/*---\nflags: [CanBlockIsTrue]\n---*/\n").Result);
        Assert.Equal(TestResult.SkipAgent, _runner.Run("/*---\nincludes: [atomicsHelper.js]\n---*/\n").Result);
        Assert.Equal(TestResult.SkipFeature, _runner.Run("/*---\nfeatures: [cross-realm]\n---*/\n").Result);
    }

    private static string HarnessFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var harness = Path.Combine(directory.FullName, "tests", "data", "test262", "harness");
            if (Directory.Exists(harness))
            {
                return harness;
            }
        }

        throw new DirectoryNotFoundException("tests/data/test262/harness not found above the test output folder.");
    }
}
