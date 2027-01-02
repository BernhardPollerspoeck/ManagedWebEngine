namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The split of a script's time into compiling and running (#1650): the realm reports with every outermost script or callback
/// how much of its time the engine spent parsing, compiling and in the JIT, so the page's figures tell both apart.
/// </summary>
public sealed class CompileTimeTests
{
    [Fact]
    public void A_script_reports_its_parse_and_compile_as_part_of_its_time()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", host));

        Assert.True(realm.Evaluate(new ScriptSource("function twice(x) { return x * 2; } console.log(twice(21));", "http://example.test/app.js")).Succeeded);

        Assert.Equal("42", Assert.Single(host.Lines));
        var run = Assert.Single(host.Runs);
        Assert.Equal("http://example.test/app.js", run.Url);
        Assert.True(run.CompileTicks > 0, "the script was parsed and compiled");
        Assert.True(run.CompileTicks <= run.Ticks, "compiling is part of the script's time");
    }

    [Fact]
    public void A_function_compiled_on_its_first_call_counts_for_the_callback_that_calls_it()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", host));

        // The function is compiled only when the timer calls it, not with the script.
        Assert.True(realm.Evaluate(new ScriptSource("setTimeout(function later() { console.log([1, 2, 3].map(x => x * 2).join()); }, 0);",
            "http://example.test/timer.js")).Succeeded);
        host.RunEventLoop(realm);

        Assert.Equal("2,4,6", Assert.Single(host.Lines));
        Assert.Equal(2, host.Runs.Count);
        var callback = host.Runs[1];
        Assert.True(callback.CompileTicks > 0, "the timer's function and its arrow function were compiled in the callback");
        Assert.True(callback.CompileTicks <= callback.Ticks);
    }

    [Fact]
    public void A_module_script_reports_the_parse_and_compile_of_its_entry_module()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", host));

        Assert.True(realm.EvaluateModule(new ScriptSource("const twice = x => x * 2; console.log(twice(4));", "http://example.test/main.mjs")).Succeeded);

        Assert.Equal("8", Assert.Single(host.Lines));
        var run = Assert.Single(host.Runs);
        Assert.Equal("http://example.test/main.mjs", run.Url);
        Assert.True(run.CompileTicks > 0, "the entry module was parsed and compiled");
        Assert.True(run.CompileTicks <= run.Ticks);
    }

    [Fact]
    public void A_script_with_a_syntax_error_reports_its_parse_as_compile_time()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", host));

        Assert.Equal(ScriptErrorKind.Syntax, realm.Evaluate(new ScriptSource("let x = ;", "http://example.test/broken.js")).Error?.Kind);
        Assert.Equal(ScriptErrorKind.Syntax, realm.EvaluateModule(new ScriptSource("export let = 1;", "http://example.test/broken.mjs")).Error?.Kind);

        Assert.Equal(["http://example.test/broken.js", "http://example.test/broken.mjs"], host.Runs.Select(r => r.Url));
        Assert.All(host.Runs, run => Assert.True(run.CompileTicks > 0 && run.CompileTicks <= run.Ticks, "its parse is its time"));
    }
}
