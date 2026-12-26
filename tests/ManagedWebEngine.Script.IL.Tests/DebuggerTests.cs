namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// What the own engine's debugger adds beyond the debugger contract (ScriptDebuggerContract in the contract tests): the real
/// frames of Error.prototype.stack in a realm with a debugger (#1497).
/// </summary>
public sealed class DebuggerTests
{
    private const string Program = "function inner() {\n  return new Error('boom');\n}\nfunction outer() {\n  return inner();\n}\nvar e = outer();\nconsole.log(e.stack);\nconsole.log(new TypeError('t').stack);\ntry { null.x; } catch (r) { console.log(r.stack); }";

    [Fact]
    public void ErrorStackListsTheRealFramesInARealmWithADebugger()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://site.test/", host) { Debugger = new ResumingDebugHost() });

        var result = realm.Evaluate(new ScriptSource(Program, "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
            [
                "Error: boom\n    at inner (https://site.test/app.js:2:3)\n    at outer (https://site.test/app.js:5:10)\n    at https://site.test/app.js:7:9",
                "TypeError: t\n    at https://site.test/app.js:9:1",
                "TypeError: Cannot read properties of null (reading 'x')\n    at https://site.test/app.js:10:7",
            ],
            host.Lines);
    }

    [Fact]
    public void ErrorStackKeepsOneAnonymousFrameWithoutADebugger()
    {
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://site.test/", host));

        Assert.True(realm.Evaluate(new ScriptSource("console.log(new Error('boom').stack);", "https://site.test/app.js")).Succeeded);

        Assert.Equal("Error: boom\n    at <anonymous>", host.Lines.Single());
    }

    [Fact]
    public void CodeWithSequencePointsRunsAsWithout()
    {
        // Async functions, generators, classes and calls with an await in their arguments, compiled with sequence points.
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://site.test/", host) { Debugger = new ResumingDebugHost() });
        const string Source = "function add(a, b) { return a + b; }\nasync function f() { return add(await 1, await Promise.resolve(2)); }\n"
            + "function* g() { yield 1; yield 2; }\nclass C { m() { try { throw new Error('x'); } catch (e) { return [...g()].join(); } } }\n"
            + "f().then(v => console.log(v + ' ' + new C().m()));";

        var result = realm.Evaluate(new ScriptSource(Source, "https://site.test/app.js"));
        host.RunEventLoop(realm);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("3 1,2", host.Lines.Single());
    }

    private sealed class ResumingDebugHost : IScriptDebugHost
    {
        public void ScriptParsed(ScriptInfo script)
        {
        }

        public ScriptResumeAction Paused(IScriptPause pause) => ScriptResumeAction.Resume;
    }
}
