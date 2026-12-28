namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The own engine's debugger beyond the debugger contract (ScriptDebuggerContract in the contract tests) and the real frames of
/// Error.prototype.stack and of uncaught errors, with and without a debugger (#1497): breakpoints per inline script, modules,
/// eval and Function code with sequence points, and code with sequence points running as without.
/// </summary>
public sealed class DebuggerTests
{
    private const string Program = "function inner() {\n  return new Error('boom');\n}\nfunction outer() {\n  return inner();\n}\nvar e = outer();\nconsole.log(e.stack);\nconsole.log(new TypeError('t').stack);\ntry { null.x; } catch (r) { console.log(r.stack); }";

    [Fact]
    public void ErrorStackListsTheRealFramesInARealmWithADebugger()
    {
        var (realm, host, _) = Realm(debugger: true);

        var result = realm.Evaluate(new ScriptSource(Program, "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        // With sequence points a runtime error is where its statement starts.
        Assert.Equal(
            [
                "Error: boom\n    at inner (https://site.test/app.js:2:10)\n    at outer (https://site.test/app.js:5:10)\n    at https://site.test/app.js:7:9",
                "TypeError: t\n    at https://site.test/app.js:9:13",
                "TypeError: Cannot read properties of null (reading 'x')\n    at https://site.test/app.js:10:7",
            ],
            host.Lines);
    }

    [Fact]
    public void ErrorStackListsTheRealFramesWithoutADebugger()
    {
        var (realm, host, _) = Realm(debugger: false);

        var result = realm.Evaluate(new ScriptSource(Program, "https://site.test/app.js", LineOffset: 20));

        Assert.True(result.Succeeded, result.Error?.Message);
        // Each frame is where it made its last call or construct (here the Error's), in the document's lines.
        Assert.Equal(
            [
                "Error: boom\n    at inner (https://site.test/app.js:22:10)\n    at outer (https://site.test/app.js:25:10)\n    at https://site.test/app.js:27:9",
                "TypeError: t\n    at https://site.test/app.js:29:13",
            ],
            host.Lines.Take(2));
    }

    [Fact]
    public void ErrorStackNamesTheModuleOfAFunctionAndAnonymousForEvalAndFunctionCode()
    {
        var (realm, host, _) = Realm(debugger: false);

        var module = realm.EvaluateModule(new ScriptSource("export function f() { return new Error('x'); }\nglobalThis.later = f;\n", "https://site.test/m.js"));
        var script = realm.Evaluate(new ScriptSource(
            "console.log(later().stack);\nconsole.log(eval('\\n new Error(\"e\")').stack);\nconsole.log(new Function('return new Error(\"g\")')().stack);",
            "https://site.test/app.js"));

        Assert.True(module.Succeeded, module.Error?.Message);
        Assert.True(script.Succeeded, script.Error?.Message);
        // The Function constructor's text is "(function anonymous(\n) {\n<body>\n})": its body is on line 3, as in V8.
        Assert.Equal(
            [
                "Error: x\n    at f (https://site.test/m.js:1:30)\n    at https://site.test/app.js:1:13",
                "Error: e\n    at <anonymous>:2:2\n    at https://site.test/app.js:2:13",
                "Error: g\n    at anonymous (<anonymous>:3:8)\n    at https://site.test/app.js:3:13",
            ],
            host.Lines);
    }

    [Fact]
    public void AnUncaughtErrorCarriesItsFramesAndPlaceForTheConsole()
    {
        var (realm, _, _) = Realm(debugger: false);

        var result = realm.Evaluate(new ScriptSource("function f() { throw new Error('x'); }\nf();", "https://site.test/app.js"));

        Assert.Equal(("Error: x", "https://site.test/app.js", 1, 22), (result.Error?.Message, result.Error?.Url, result.Error?.Line, result.Error?.Column));
        Assert.Equal("at f (https://site.test/app.js:1:22)\n    at https://site.test/app.js:2:1", result.Error!.Stack!.Trim());
    }

    [Fact]
    public void AModuleEvalCodeAndFunctionCodePauseWithTheirOwnScopes()
    {
        var (realm, _, debugHost) = Realm(debugger: true);
        realm.Debugger!.SetBreakpoint("https://site.test/m.js", 2);

        var module = realm.EvaluateModule(new ScriptSource("const m = 1;\nexport const n = m + 1;\n", "https://site.test/m.js"));
        var script = realm.Evaluate(new ScriptSource("eval('var q = 1;\\ndebugger;');\nnew Function('debugger;')();", "https://site.test/app.js"));

        Assert.True(module.Succeeded, module.Error?.Message);
        Assert.True(script.Succeeded, script.Error?.Message);
        // The Function constructor's text is "(function anonymous(\n) {\n<body>\n})": its body starts on line 3.
        Assert.Equal(
            [
                (ScriptPauseReason.Breakpoint, "https://site.test/m.js", 2, "m"),
                (ScriptPauseReason.DebuggerStatement, string.Empty, 2, ""),
                (ScriptPauseReason.DebuggerStatement, string.Empty, 3, "anonymous"),
            ],
            debugHost.Pauses.Select(p => (p.Reason, p.Frame.Url, p.Frame.Line, p.Reason == ScriptPauseReason.Breakpoint ? "m" : p.Frame.FunctionName)));
        Assert.Equal(ScriptScopeType.Module, debugHost.Pauses[0].Frame.Scopes[0].Type);
        Assert.Equal(ScriptScopeType.Local, debugHost.Pauses[2].Frame.Scopes[0].Type);
        Assert.Equal(4, realm.Debugger.Scripts.Count);
    }

    [Fact]
    public void ABreakpointInOneInlineScriptDoesNotPauseAnotherOfTheSameUrl()
    {
        // Inline scripts all have the document's URL; each covers its own lines of it (the first lines 2 to 5, the second 11
        // and 12). A breakpoint on a line without code in the first, or between the two, does not move into the second.
        const string Page = "https://site.test/page.html";
        var (realm, _, debugHost) = Realm(debugger: true);
        realm.Debugger!.SetBreakpoint(Page, 3);
        realm.Debugger.SetBreakpoint(Page, 5);
        realm.Debugger.SetBreakpoint(Page, 7);

        realm.Evaluate(new ScriptSource("var a = 1;\nvar b = 2;\n\n", Page, LineOffset: 1));
        realm.Evaluate(new ScriptSource("var c = 3;\nvar d = 4;", Page, LineOffset: 10));

        Assert.Equal([3], debugHost.Pauses.Select(p => p.Frame.Line));
    }

    [Fact]
    public void CodeWithSequencePointsRunsAsWithout()
    {
        // Async functions, generators, classes and calls with an await in their arguments, compiled with sequence points.
        var (realm, host, _) = Realm(debugger: true);
        const string Source = "function add(a, b) { return a + b; }\nasync function f() { return add(await 1, await Promise.resolve(2)); }\n"
            + "function* g() { yield 1; yield 2; }\nclass C { m() { try { throw new Error('x'); } catch (e) { return [...g()].join(); } } }\n"
            + "f().then(v => console.log(v + ' ' + new C().m()));";

        var result = realm.Evaluate(new ScriptSource(Source, "https://site.test/app.js"));
        host.RunEventLoop(realm);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("3 1,2", host.Lines.Single());
    }

    private static (IScriptRealm Realm, TestHost Host, RecordingDebugHost DebugHost) Realm(bool debugger)
    {
        var host = new TestHost();
        var debugHost = new RecordingDebugHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://site.test/", host) { Debugger = debugger ? debugHost : null });
        return (realm, host, debugHost);
    }

    private sealed class RecordingDebugHost : IScriptDebugHost
    {
        public List<(ScriptPauseReason Reason, ScriptCallFrame Frame)> Pauses { get; } = [];

        public void ScriptParsed(ScriptInfo script)
        {
        }

        public ScriptResumeAction Paused(IScriptPause pause)
        {
            Pauses.Add((pause.Reason, pause.CallFrames[0]));
            return ScriptResumeAction.Resume;
        }
    }
}
