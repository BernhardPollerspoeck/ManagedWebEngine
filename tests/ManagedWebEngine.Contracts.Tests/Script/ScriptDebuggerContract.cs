using ManagedWebEngine.Script;

namespace ManagedWebEngine.Contracts.Tests.Script;

/// <summary>
/// The debugger contract (<see cref="IScriptDebugger"/>) against a debug host that records every pause and answers it with
/// the next action of a script.
/// </summary>
public abstract class ScriptDebuggerContract
{
    private const string Url = "https://example.test/app.js";

    // Lines:            1                2                    3              4    5               6           7
    private const string Program = "function twice(a) {\n  var b = a * 2;\n  return b;\n}\nvar x = 1;\nx = twice(x);\nx += 10;\n";

    protected abstract IScriptEngine CreateEngine();

    [Fact]
    public void Parsed_scripts_reach_the_host_with_url_source_and_line_offset()
    {
        var (realm, debugHost, _) = CreateRealm();

        realm.Evaluate(new ScriptSource("var a = 1;", "https://example.test/page.html", LineOffset: 9));

        var script = Assert.Single(debugHost.Parsed);
        Assert.Equal(("https://example.test/page.html", "var a = 1;", 9), (script.Url, script.Source, script.LineOffset));
        Assert.Equal(script, Assert.Single(realm.Debugger!.Scripts));
    }

    [Fact]
    public void A_breakpoint_pauses_before_the_line_with_frames_and_scopes()
    {
        var (realm, debugHost, _) = CreateRealm();
        realm.Debugger!.SetBreakpoint(Url, 2);

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        var pause = Assert.Single(debugHost.Pauses);
        Assert.Equal(ScriptPauseReason.Breakpoint, pause.Reason);
        Assert.Equal([("twice", 2, 3), ("", 6, 5)], pause.Frames.Select(f => (f.FunctionName, f.Line, f.Column)));
        Assert.All(pause.Frames, frame => Assert.Equal((Url, debugHost.Parsed[0].Id), (frame.Url, frame.ScriptId)));
        var local = pause.Frames[0].Scopes[0];
        Assert.Equal(ScriptScopeType.Local, local.Type);
        Assert.Contains("a=1", pause.LocalVariables);
        Assert.Equal(ScriptScopeType.Global, pause.Frames[0].Scopes[^1].Type);
    }

    [Fact]
    public void A_removed_breakpoint_does_not_pause()
    {
        var (realm, debugHost, _) = CreateRealm();
        realm.Debugger!.SetBreakpoint(Url, 2);
        realm.Debugger.RemoveBreakpoint(Url, 2);

        realm.Evaluate(new ScriptSource(Program, Url));

        Assert.Empty(debugHost.Pauses);
    }

    [Fact]
    public void Step_over_into_and_out_pause_at_the_expected_lines()
    {
        var (realm, debugHost, _) = CreateRealm();
        realm.Debugger!.SetBreakpoint(Url, 5);
        debugHost.Actions.Enqueue(ScriptResumeAction.StepOver);
        debugHost.Actions.Enqueue(ScriptResumeAction.StepInto);
        debugHost.Actions.Enqueue(ScriptResumeAction.StepOver);
        debugHost.Actions.Enqueue(ScriptResumeAction.StepOut);
        debugHost.Actions.Enqueue(ScriptResumeAction.StepOver);

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        // 5 (breakpoint) -over-> 6 -into-> 2 in twice -over-> 3 -out-> 7 in the caller (after the call's assignment) -over-> done.
        Assert.Equal(
            [(ScriptPauseReason.Breakpoint, 5, 1), (ScriptPauseReason.Step, 6, 1), (ScriptPauseReason.Step, 2, 2),
                (ScriptPauseReason.Step, 3, 2), (ScriptPauseReason.Step, 7, 1)],
            debugHost.Pauses.Select(p => (p.Reason, p.Frames[0].Line, p.Frames.Count)));
        Assert.Equal("12", Evaluate(realm, "x"));
    }

    [Fact]
    public void Evaluate_on_a_frame_sees_its_variables_and_can_change_the_innermost_one()
    {
        var (realm, debugHost, _) = CreateRealm();
        realm.Debugger!.SetBreakpoint(Url, 3);
        debugHost.OnPause = pause =>
        {
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "a + b", new ScriptValueOptions(ReturnByValue: true))));
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(1, "x", new ScriptValueOptions(ReturnByValue: true))));
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "b = 100", new ScriptValueOptions(ReturnByValue: true))));
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "missing.y", new ScriptValueOptions())));
        };

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["3", "1", "100", "error ReferenceError"], debugHost.Evaluations);
        Assert.Equal("110", Evaluate(realm, "x"));
    }

    [Fact]
    public void Evaluate_on_a_frame_works_after_a_pause_longer_than_the_time_limit()
    {
        var limit = TimeSpan.FromMilliseconds(200);
        var (realm, debugHost, _) = CreateRealm(new ScriptLimits { Timeout = limit });
        realm.Debugger!.SetBreakpoint(Url, 3);
        debugHost.OnPause = pause =>
        {
            // The person looks at the paused page for a while before evaluating: the time passing is the point here.
            Thread.Sleep(limit * 3);
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "a + b", new ScriptValueOptions(ReturnByValue: true))));
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(1, "x", new ScriptValueOptions(ReturnByValue: true))));
        };

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["3", "1"], debugHost.Evaluations);
    }

    [Fact]
    public void Evaluate_on_a_frame_works_where_the_page_may_not_compile_strings()
    {
        // A Content Security Policy without 'unsafe-eval' blocks eval for the page's scripts, not for the person debugging.
        var (realm, debugHost, host) = CreateRealm();
        host.CompilationRefusal = "Evaluating a string as JavaScript violates the Content Security Policy.";
        realm.Debugger!.SetBreakpoint(Url, 3);
        debugHost.OnPause = pause =>
        {
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "a + b", new ScriptValueOptions(ReturnByValue: true))));
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(1, "x + 1", new ScriptValueOptions(ReturnByValue: true))));
        };

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["3", "2"], debugHost.Evaluations);
    }

    [Fact]
    public void An_evaluation_on_a_frame_stops_at_the_time_limit_and_the_pause_stays_usable()
    {
        var (realm, debugHost, _) = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(200) });
        realm.Debugger!.SetBreakpoint(Url, 3);
        debugHost.OnPause = pause =>
        {
            debugHost.Evaluations.Add(pause.EvaluateOnFrame(0, "for (;;) {}", new ScriptValueOptions()).Exception?.Kind.ToString() ?? "no error");
            debugHost.Evaluations.Add(Describe(pause.EvaluateOnFrame(0, "a + b", new ScriptValueOptions(ReturnByValue: true))));
        };

        var result = realm.Evaluate(new ScriptSource(Program, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["Limit", "3"], debugHost.Evaluations);
    }

    [Fact]
    public void A_pause_cannot_evaluate_once_the_realm_goes_on()
    {
        var (realm, debugHost, _) = CreateRealm();
        IScriptPause? kept = null;
        realm.Debugger!.SetBreakpoint(Url, 3);
        debugHost.OnPause = pause => kept = pause;

        realm.Evaluate(new ScriptSource(Program, Url));

        Assert.Throws<InvalidOperationException>(() => kept!.EvaluateOnFrame(0, "a", new ScriptValueOptions()));
    }

    [Fact]
    public void A_debugger_statement_pauses()
    {
        var (realm, debugHost, _) = CreateRealm();

        realm.Evaluate(new ScriptSource("var q = 1;\ndebugger;\nq++;", Url));

        Assert.Equal([(ScriptPauseReason.DebuggerStatement, 2)], debugHost.Pauses.Select(p => (p.Reason, p.Frames[0].Line)));
    }

    [Fact]
    public void Exceptions_pause_by_the_pause_on_exceptions_state()
    {
        const string Source = "try {\n  throw new Error('caught');\n} catch (e) {}\nfunction f() {\n  throw new Error('uncaught');\n}\nf();\n";
        var (realm, debugHost, _) = CreateRealm();

        realm.Evaluate(new ScriptSource(Source, Url));
        Assert.Empty(debugHost.Pauses);

        realm.Debugger!.PauseOnExceptions = ScriptExceptionPause.Uncaught;
        var result = realm.Evaluate(new ScriptSource(Source, Url));
        Assert.Equal("Error: uncaught", result.Error?.Message);
        Assert.Equal([(ScriptPauseReason.Exception, 5)], debugHost.Pauses.Select(p => (p.Reason, p.Frames[0].Line)));

        debugHost.Pauses.Clear();
        realm.Debugger.PauseOnExceptions = ScriptExceptionPause.All;
        realm.Evaluate(new ScriptSource(Source, Url));
        Assert.Equal([2, 5], debugHost.Pauses.Select(p => p.Frames[0].Line));
    }

    [Fact]
    public void A_requested_pause_stops_at_the_next_statement()
    {
        var (realm, debugHost, _) = CreateRealm();
        realm.Debugger!.RequestPause();

        realm.Evaluate(new ScriptSource(Program, Url));

        Assert.Equal([(ScriptPauseReason.Requested, 1)], debugHost.Pauses.Select(p => (p.Reason, p.Frames[0].Line)));
    }

    [Fact]
    public void A_realm_without_a_debug_host_has_no_debugger()
    {
        var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, new ScriptEngineContract.RecordingHost()));

        Assert.Null(realm.Debugger);
    }

    private static string Evaluate(IScriptRealm realm, string expression) =>
        realm.EvaluateValue(expression, new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json!;

    private static string Describe(ScriptEvaluation evaluation) =>
        evaluation.Exception is { } error ? $"error {error.Name}" : evaluation.Value!.Json ?? evaluation.Value.Description ?? "?";

    private (IScriptRealm Realm, RecordingDebugHost DebugHost, ScriptEngineContract.RecordingHost Host) CreateRealm(ScriptLimits? limits = null)
    {
        var host = new ScriptEngineContract.RecordingHost();
        var debugHost = new RecordingDebugHost();
        var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host) { Debugger = debugHost, Limits = limits ?? ScriptLimits.Default });
        debugHost.Realm = realm;
        return (realm, debugHost, host);
    }

    private sealed record RecordedPause(ScriptPauseReason Reason, IReadOnlyList<ScriptCallFrame> Frames, IReadOnlyList<string> LocalVariables);

    private sealed class RecordingDebugHost : IScriptDebugHost
    {
        public IScriptRealm? Realm { get; set; }

        public List<ScriptInfo> Parsed { get; } = [];

        public List<RecordedPause> Pauses { get; } = [];

        public Queue<ScriptResumeAction> Actions { get; } = new();

        public List<string> Evaluations { get; } = [];

        public Action<IScriptPause>? OnPause { get; set; }

        public void ScriptParsed(ScriptInfo script) => Parsed.Add(script);

        public ScriptResumeAction Paused(IScriptPause pause)
        {
            // The remote objects of the scopes are readable while paused.
            var locals = pause.CallFrames[0].Scopes[0].Object.ObjectId is { } id
                ? Realm!.GetProperties(id, true, null)?.Select(p => $"{p.Name}={p.Value.Json ?? p.Value.Description}").ToList() ?? []
                : [];
            Pauses.Add(new RecordedPause(pause.Reason, pause.CallFrames, locals));
            OnPause?.Invoke(pause);
            return Actions.Count > 0 ? Actions.Dequeue() : ScriptResumeAction.Resume;
        }
    }
}

public sealed class JintScriptDebuggerContract : ScriptDebuggerContract
{
    protected override IScriptEngine CreateEngine() => new ManagedWebEngine.Script.Jint.JintScriptEngine();
}

public sealed class ILScriptDebuggerContract : ScriptDebuggerContract
{
    protected override IScriptEngine CreateEngine() => new ManagedWebEngine.Script.IL.ILScriptEngine();
}
