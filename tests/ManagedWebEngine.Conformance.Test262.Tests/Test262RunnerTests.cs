using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Conformance.Test262.Tests;

/// <summary>The runner against Jint and the vendored harness of tests/data/test262.</summary>
public sealed class Test262RunnerTests : IDisposable
{
    private readonly Test262Runner _runner = new(new JintScriptEngine(), HarnessFolder());
    private readonly string _folder = Directory.CreateTempSubdirectory("test262-runner-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_passing_test_passes_and_a_failing_assert_fails()
    {
        Assert.Equal(TestResult.Pass, Run("/*---\ndescription: ok\n---*/\nassert.sameValue(1 + 1, 2);").Result);

        var failing = Run("/*---\ndescription: bad\n---*/\nassert.sameValue(1, 2, 'one is not two');");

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

        Assert.Equal(TestResult.Pass, Run(Parse).Result);
        Assert.Equal(TestResult.Pass, Run(Runtime).Result);
        Assert.Equal(TestResult.Fail, Run(WrongName).Result);
        Assert.Equal(TestResult.Fail, Run(NoError).Result);
        Assert.Equal(TestResult.Pass, Run(OwnClass).Result);
    }

    [Fact]
    public void An_async_test_passes_when_it_calls_done_and_fails_otherwise()
    {
        const string Done = "/*---\nflags: [async]\n---*/\nPromise.resolve(1).then(function () { $DONE(); });";
        const string DoneLater = "/*---\nflags: [async]\n---*/\nsetTimeout(function () { queueMicrotask(function () { $DONE(); }); }, 10);";
        const string DoneWithError = "/*---\nflags: [async]\n---*/\nPromise.reject(new TypeError('nope')).then($DONE, $DONE);";
        const string NeverDone = "/*---\nflags: [async]\n---*/\nvar x = 1;";

        Assert.Equal(TestResult.Pass, Run(Done).Result);
        Assert.Equal(TestResult.Pass, Run(DoneLater).Result);
        var failed = Run(DoneWithError);
        Assert.Equal(TestResult.Fail, failed.Result);
        Assert.Contains("TypeError: nope", failed.Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.Fail, Run(NeverDone).Result);
    }

    [Fact]
    public void A_default_test_runs_in_both_modes_and_the_flags_pick_one()
    {
        // Assigning to an undeclared name works in non-strict code and throws in strict code.
        const string Undeclared = "undeclared = 1;";

        var both = Run("/*---\ndescription: both\n---*/\n" + Undeclared);
        Assert.Equal(TestResult.Fail, both.Result);
        Assert.StartsWith("strict:", both.Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.Pass, Run("/*---\nflags: [noStrict]\n---*/\n" + Undeclared).Result);
        Assert.Equal(TestResult.Fail, Run("/*---\nflags: [onlyStrict]\n---*/\n" + Undeclared).Result);
        Assert.Equal(TestResult.Pass, Run("/*---\nflags: [onlyStrict]\n---*/\nassert.sameValue(this, undefined === this ? undefined : this); (function () { assert.sameValue(this, undefined); })();").Result);
    }

    [Fact]
    public void A_raw_test_runs_without_harness_and_without_strict_prefix()
    {
        Assert.Equal(TestResult.Pass, Run("/*---\nflags: [raw]\n---*/\nif (typeof assert !== 'undefined') throw 1; with ({}) {}").Result);
    }

    [Fact]
    public void Prelude_provides_262_and_print()
    {
        var result = Run("""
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
    public void Agent_tests_and_skipped_features_are_skipped()
    {
        Assert.Equal(TestResult.SkipAgent, Run("/*---\nflags: [CanBlockIsTrue]\n---*/\n").Result);
        Assert.Equal(TestResult.SkipAgent, Run("/*---\nincludes: [atomicsHelper.js]\n---*/\n").Result);
        Assert.Equal(TestResult.SkipFeature, Run("/*---\nfeatures: [cross-realm]\n---*/\n").Result);
    }

    [Fact]
    public void With_shared_memory_agents_run_and_only_CanBlockIsFalse_is_skipped()
    {
        var own = new Test262Runner(new ILScriptEngine(), HarnessFolder(), FeatureSkipList.For("il"), sharedMemory: true);
        var path = Path.Combine(_folder, "blocking.js");
        string[] sources =
        [
            "/*---\nflags: [CanBlockIsTrue]\nfeatures: [SharedArrayBuffer, Atomics]\n---*/\n" +
            "assert.sameValue(Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 0), 'timed-out');",
            "/*---\nflags: [CanBlockIsFalse]\n---*/\n",
            // An agent waits on the broadcast buffer; the main realm notifies until it wakes it (a state, no fixed time).
            "/*---\nincludes: [atomicsHelper.js]\nfeatures: [SharedArrayBuffer, Atomics]\n---*/\n" +
            "$262.agent.start('$262.agent.receiveBroadcast(function (sab, id) { var i32 = new Int32Array(sab);' +\n" +
            "  ' $262.agent.report(id + \\':\\' + Atomics.wait(i32, 0, 0)); $262.agent.leaving(); });');\n" +
            "var i32 = new Int32Array(new SharedArrayBuffer(8));\n" +
            "$262.agent.broadcast(i32.buffer, 7);\n" +
            "while (Atomics.notify(i32, 0, 1) === 0) {}\n" +
            "assert.sameValue($262.agent.getReport(), '7:ok');",
        ];
        var outcomes = sources.Select(source =>
        {
            File.WriteAllText(path, source);
            return own.Run(source, new Uri(path).AbsoluteUri);
        }).ToArray();

        Assert.Equal([TestResult.Pass, TestResult.SkipAgent, TestResult.Pass], outcomes.Select(outcome => outcome.Result));
    }

    [Fact]
    public void A_module_test_runs_as_module_and_imports_the_files_next_to_it()
    {
        File.WriteAllText(Path.Combine(_folder, "answer_FIXTURE.js"), "export var answer = 42;");

        var module = Run("/*---\nflags: [module]\n---*/\nimport { answer } from './answer_FIXTURE.js';\n" +
                         "assert.sameValue(answer, 42); assert.sameValue(this, undefined);");
        var missing = Run("/*---\nflags: [module]\nnegative:\n  phase: resolution\n  type: SyntaxError\n---*/\n" +
                          "$DONOTEVALUATE();\nimport { nothing } from './answer_FIXTURE.js';");
        var parse = Run("/*---\nflags: [module]\nnegative:\n  phase: parse\n  type: SyntaxError\n---*/\n$DONOTEVALUATE();\nawait = 1;");

        Assert.Equal(TestResult.Pass, module.Result);
        Assert.Equal(TestResult.Pass, missing.Result);
        Assert.Equal(TestResult.Pass, parse.Result);
    }

    [Fact]
    public void Dynamic_import_in_a_classic_test_loads_the_file_next_to_it()
    {
        File.WriteAllText(Path.Combine(_folder, "value_FIXTURE.js"), "export default 'loaded';");

        var result = Run("/*---\nflags: [async]\n---*/\nimport('./value_FIXTURE.js').then(function (ns) {\n" +
                         "  assert.sameValue(ns.default, 'loaded'); }).then($DONE, $DONE);");

        Assert.Equal(TestResult.Pass, result.Result);
    }

    [Fact]
    public void The_own_engine_runs_Temporal_part_one_by_path_and_skips_part_two()
    {
        var own = FeatureSkipList.For("il");
        Assert.True(FeatureSkipList.RunsAnyway(own, "Temporal", "file:///t/test/built-ins/Temporal/PlainDate/prototype/add/basic.js"));
        Assert.True(FeatureSkipList.RunsAnyway(own, "Temporal", "file:///t/test/built-ins/Temporal/Now/instant/return-value.js"));
        Assert.False(FeatureSkipList.RunsAnyway(own, "Temporal", "file:///t/test/built-ins/Temporal/ZonedDateTime/from/basic.js"));
        Assert.False(FeatureSkipList.RunsAnyway(own, "Temporal", "file:///t/test/built-ins/Temporal/Now/zonedDateTimeISO/basic.js"));
        Assert.False(FeatureSkipList.RunsAnyway(own, "Temporal", "file:///t/test/intl402/Temporal/PlainDate/from/basic.js"));
        Assert.False(FeatureSkipList.RunsAnyway(own, "BigInt", "file:///t/test/built-ins/Temporal/PlainDate/from/basic.js"));
        Assert.False(FeatureSkipList.RunsAnyway(FeatureSkipList.For("jint"), "Temporal", "file:///t/test/built-ins/Temporal/PlainDate/from/basic.js"));
    }

    /// <summary>Runs a test as the file test.js in this test's own folder.</summary>
    [Fact]
    public void The_own_engine_runs_the_harness_with_its_own_skip_list()
    {
        var own = new Test262Runner(new ILScriptEngine(), HarnessFolder(), FeatureSkipList.For("il"));
        var path = Path.Combine(_folder, "own.js");
        string[] sources =
        [
            "/*---\ndescription: ok\n---*/\nassert.sameValue(1 + 1, 2); assert.throws(TypeError, function () { null.x; });",
            "/*---\ndescription: bad\n---*/\nassert.sameValue(1, 2, 'one is not two');",
            "/*---\nfeatures: [Temporal]\n---*/\nTemporal.Now.instant();",
        ];
        var outcomes = sources.Select(source =>
        {
            File.WriteAllText(path, source);
            return own.Run(source, new Uri(path).AbsoluteUri);
        }).ToArray();

        Assert.Equal(TestResult.Pass, outcomes[0].Result);
        Assert.Equal(TestResult.Fail, outcomes[1].Result);
        Assert.Contains("one is not two", outcomes[1].Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.SkipFeature, outcomes[2].Result);
        // Jint's list is unchanged: it runs generator and class tests; the own engine runs class tests since #1407 and
        // generator and async iteration tests since #1414.
        Assert.DoesNotContain("generators", FeatureSkipList.For("jint").Keys);
        Assert.DoesNotContain("class", FeatureSkipList.For("il").Keys);
        Assert.DoesNotContain("generators", FeatureSkipList.For("il").Keys);
        Assert.DoesNotContain("async-iteration", FeatureSkipList.For("il").Keys);
    }

    private TestOutcome Run(string source)
    {
        var path = Path.Combine(_folder, "test.js");
        File.WriteAllText(path, source);
        return _runner.Run(source, new Uri(path).AbsoluteUri);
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
