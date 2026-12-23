using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Conformance.Test262;

/// <summary>The outcome of one test file: passed, failed or skipped, with a short note (the reason or the error).</summary>
internal sealed record TestOutcome(TestResult Result, string Note)
{
    public static TestOutcome Pass { get; } = new(TestResult.Pass, string.Empty);
}

internal enum TestResult
{
    Pass,
    Fail,

    /// <summary>A test that needs a feature on <see cref="FeatureSkipList"/>.</summary>
    SkipFeature,

    /// <summary>
    /// An Atomics/agent test: it depends on whether the main thread can block (CanBlockIsTrue/False) or needs
    /// <c>$262.agent</c> (it includes atomicsHelper.js).
    /// </summary>
    SkipAgent,
}

/// <summary>
/// Runs test262 files against an <see cref="IScriptEngine"/> as INTERPRETING.md describes: each run in a fresh realm,
/// first the prelude (<c>$262</c>, <c>print</c>), then the harness includes, then the test; in strict and non-strict mode
/// unless the flags say otherwise, a module test (flag <c>module</c>) once with <see cref="IScriptRealm.EvaluateModule"/>.
/// The test's URL is its file URL, so its module imports and <c>import()</c> load the files next to it (the fixtures).
/// A negative test passes when the error's constructor name is the expected type.
/// </summary>
/// <param name="sharedMemory">
/// The engine has SharedArrayBuffer and Atomics (#1469): its realms are cross-origin isolated, and as their agent can block
/// (no document), the tests with the flag CanBlockIsTrue run, and so do the agent tests (<c>$262.agent</c>, <see cref="Agents"/>);
/// only those with CanBlockIsFalse are skipped.
/// </param>
internal sealed class Test262Runner(IScriptEngine engine, string harnessFolder, IReadOnlyDictionary<string, string>? skipFeatures = null,
    bool sharedMemory = false)
{
    /// <summary>The features this run skips: the engine's list of <see cref="FeatureSkipList"/>, Jint's by default.</summary>
    private readonly IReadOnlyDictionary<string, string> _skipFeatures = skipFeatures ?? FeatureSkipList.Features;

    private const string AsyncComplete = "Test262:AsyncTestComplete";
    private const string AsyncFailure = "Test262:AsyncTestFailure:";

    /// <summary>The prefix with which a host function hands an error back to the prelude, which throws it in script.</summary>
    private const string ErrorMarker = "\u0001test262-error:";

    /// <summary>
    /// The limits per test: an explicit call depth of 2000, a hard stop in Jint (the default since #1450 is no counted depth, only
    /// the thread's stack, whose RangeError a test can catch), so a runaway recursion ends the same way on every worker
    /// thread, and 10 s per script.
    /// </summary>
    public static ScriptLimits Limits { get; } = new() { Timeout = TimeSpan.FromSeconds(10), MaxRecursionDepth = 2000 };

    /// <summary>How long the microtasks and timers of one run may take after the test script.</summary>
    private static readonly TimeSpan EventLoopTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Builds <c>$262</c> and <c>print</c> from the host functions <see cref="DefineHostFunctions"/> defines (objects
    /// cannot cross the contract), then removes the helpers from the global object.
    /// </summary>
    private static readonly string Prelude = $$"""
        (function (global) {
          var evalScriptIn = global.__test262EvalScript, newRealm = global.__test262CreateRealm, hostPrint = global.__test262Print;
          var self = global.__test262Self;
          var agentStart = global.__test262AgentStart, agentBroadcast = global.__test262AgentBroadcast;
          var agentGetReport = global.__test262AgentGetReport, agentSleep = global.__test262AgentSleep, agentNow = global.__test262AgentNow;
          delete global.__test262AgentStart; delete global.__test262AgentBroadcast; delete global.__test262AgentGetReport;
          delete global.__test262AgentSleep; delete global.__test262AgentNow;
          delete global.__test262Self; delete global.__test262EvalScript; delete global.__test262CreateRealm; delete global.__test262Print;
          function check(result) {
            if (typeof result === 'string' && result.indexOf('{{ErrorMarker}}') === 0) {
              var text = result.substring({{ErrorMarker.Length}}), colon = text.indexOf(':');
              var name = text.substring(0, colon), message = text.substring(colon + 1);
              var Constructor = typeof global[name] === 'function' ? global[name] : Error;
              throw new Constructor(message);
            }
            return result;
          }
          function makeRealm(id) {
            return {
              evalScript: function (code) { return check(evalScriptIn(id, String(code))); },
              createRealm: function () { return makeRealm(newRealm()); },
              gc: function () {},
              detachArrayBuffer: function (buffer) {
                if (typeof buffer.transfer !== 'function') { throw new TypeError('detachArrayBuffer is not supported'); }
                buffer.transfer();
                return null;
              },
              agent: agentStart ? {
                start: function (source) { check(agentStart(String(source))); },
                broadcast: function (buffer, id) {
                  global.__test262Broadcast = buffer;
                  try { check(agentBroadcast(id === undefined ? 0 : Number(id))); } finally { delete global.__test262Broadcast; }
                },
                getReport: function () { return agentGetReport(); },
                sleep: function (ms) { agentSleep(Number(ms)); },
                monotonicNow: function () { return agentNow(); }
              } : {}
            };
          }
          var $262 = makeRealm(self);
          $262.global = global;
          $262.IsHTMLDDA = undefined;
          Object.defineProperty(global, '$262', { value: $262, writable: true, enumerable: false, configurable: true });
          Object.defineProperty(global, 'print', {
            value: function print() { hostPrint(Array.prototype.join.call(arguments, ' ')); },
            writable: true, enumerable: false, configurable: true
          });
        })(globalThis);
        """;

    private readonly Dictionary<string, string> _harness = new(StringComparer.Ordinal);
    private readonly Lock _harnessLock = new();

    /// <summary>Runs the test <paramref name="source"/> of the file at <paramref name="url"/> (a <c>file:</c> URL).</summary>
    public TestOutcome Run(string source, string url)
    {
        var meta = Frontmatter.Parse(source);
        // With shared memory the agents run (Agents); without it, every test that uses them or blocking is skipped.
        var agentSkipped = sharedMemory ? meta.Flags.Contains("CanBlockIsFalse") : meta.CanBlock || meta.Includes.Contains("atomicsHelper.js");
        if (agentSkipped)
        {
            return new TestOutcome(TestResult.SkipAgent, "Atomics/agent test (CanBlock flag or $262.agent)");
        }

        if (meta.Features.FirstOrDefault(f => _skipFeatures.ContainsKey(f) && !FeatureSkipList.RunsAnyway(_skipFeatures, f, url)) is { } feature)
        {
            return new TestOutcome(TestResult.SkipFeature, $"feature {feature}");
        }

        if (meta.Module)
        {
            return RunOnce(source, meta, url, Mode.Module);
        }

        if (meta.Raw || meta.NoStrict)
        {
            return RunOnce(source, meta, url, Mode.NonStrict);
        }

        if (meta.OnlyStrict)
        {
            return RunOnce(source, meta, url, Mode.Strict);
        }

        var sloppy = RunOnce(source, meta, url, Mode.NonStrict);
        return sloppy.Result != TestResult.Pass ? sloppy : RunOnce(source, meta, url, Mode.Strict);
    }

    private enum Mode
    {
        NonStrict,
        Strict,
        Module,
    }

    private TestOutcome RunOnce(string source, Frontmatter meta, string url, Mode runMode)
    {
        var mode = runMode switch
        {
            Mode.Strict => "strict",
            Mode.Module => "module",
            _ => "non-strict",
        };
        var host = new RunnerHost();
        var realms = new List<IScriptRealm>();
        using var agents = sharedMemory ? new Agents(engine, Limits, url) : null;
        try
        {
            var realm = CreateRealm(host, realms, url, agents);
            if (!meta.Raw)
            {
                var includes = new List<string> { "assert.js", "sta.js" };
                if (meta.Async)
                {
                    includes.Add("doneprintHandle.js");
                }

                includes.AddRange(meta.Includes);
                foreach (var include in includes.Distinct(StringComparer.Ordinal))
                {
                    var harness = realm.Evaluate(new ScriptSource(Harness(include), include));
                    if (harness.Error is { } error)
                    {
                        return new TestOutcome(TestResult.Fail, $"{mode}: harness {include} failed: {OneLine(error.Message)}");
                    }
                }
            }

            var result = runMode switch
            {
                Mode.Module => realm.EvaluateModule(new ScriptSource(source, url)),
                Mode.Strict => realm.Evaluate(new ScriptSource("\"use strict\";\n" + source, url)),
                _ => realm.Evaluate(new ScriptSource(source, url)),
            };
            if (meta.NegativeType is { } expected)
            {
                if (result.Error is not { } error)
                {
                    return new TestOutcome(TestResult.Fail, $"{mode}: expected {meta.NegativePhase} {expected}, but no error was thrown");
                }

                if (error.Name != expected)
                {
                    return new TestOutcome(TestResult.Fail, $"{mode}: expected {expected}, got {OneLine(error.Message)}");
                }

                if (meta.NegativePhase == "parse" && error.Kind != ScriptErrorKind.Syntax)
                {
                    return new TestOutcome(TestResult.Fail, $"{mode}: expected a parse error, got a runtime {expected}");
                }

                return TestOutcome.Pass;
            }

            if (result.Error is { } thrown)
            {
                return new TestOutcome(TestResult.Fail, $"{mode}: {OneLine(thrown.Message)}");
            }

            // An async test with agents waits for $DONE even while its queues are empty: an agent's notify may still settle
            // one of its waitAsync promises.
            var waitForAgents = meta.Async && agents is { Any: true };
            if (RunEventLoop(realm, host, () => waitForAgents && !host.Printed.Any(line => line == AsyncComplete
                    || line.StartsWith(AsyncFailure, StringComparison.Ordinal))) is { } loopError)
            {
                return new TestOutcome(TestResult.Fail, $"{mode}: {loopError}");
            }

            if (!meta.Async)
            {
                return TestOutcome.Pass;
            }

            if (host.Printed.FirstOrDefault(line => line.StartsWith(AsyncFailure, StringComparison.Ordinal)) is { } failure)
            {
                return new TestOutcome(TestResult.Fail, $"{mode}: {OneLine(failure[AsyncFailure.Length..])}");
            }

            return host.Printed.Contains(AsyncComplete)
                ? TestOutcome.Pass
                : new TestOutcome(TestResult.Fail, $"{mode}: $DONE was not called");
        }
        finally
        {
            foreach (var realm in realms)
            {
                realm.Dispose();
            }
        }
    }

    /// <summary>Runs the queued microtasks and timers; returns the error of the first callback that throws.</summary>
    private static string? RunEventLoop(IScriptRealm realm, RunnerHost host, Func<bool> keepWaiting)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (clock.Elapsed > EventLoopTimeout)
            {
                return "the microtasks and timers did not finish within 10 s";
            }

            if (host.Next() is not { } callback)
            {
                if (!keepWaiting())
                {
                    return null;
                }

                Thread.Sleep(1);
                continue;
            }

            if (realm.Invoke(callback).Error is { } error)
            {
                return OneLine(error.Message);
            }
        }
    }

    /// <summary>A realm with the prelude; realm number n of a run is <c>$262.createRealm()</c> number n.</summary>
    private IScriptRealm CreateRealm(RunnerHost host, List<IScriptRealm> realms, string url, Agents? agents)
    {
        var realm = engine.CreateRealm(new ScriptRealmOptions(url, host) { Limits = Limits, CrossOriginIsolated = sharedMemory });
        realm.DefineGlobal("__test262Self", realms.Count);
        realms.Add(realm);
        DefineHostFunctions(realm, host, realms, url, agents);
        if (agents is not null)
        {
            DefineAgentFunctions(realm, agents);
        }

        var prelude = realm.Evaluate(new ScriptSource(Prelude, "test262-prelude.js"));
        if (prelude.Error is { } error)
        {
            throw new InvalidOperationException($"The test262 prelude failed: {error.Message}");
        }

        return realm;
    }

    private void DefineHostFunctions(IScriptRealm realm, RunnerHost host, List<IScriptRealm> realms, string url, Agents? agents)
    {
        realm.DefineGlobal("__test262Print", new ScriptFunction(arguments =>
        {
            host.Printed.Add(arguments.Count > 0 ? arguments[0]?.ToString() ?? string.Empty : string.Empty);
            return null;
        }));
        realm.DefineGlobal("__test262CreateRealm", new ScriptFunction(_ =>
        {
            CreateRealm(host, realms, url, agents);
            return realms.Count - 1;
        }));
        // evalScript runs the code as a global script of the target realm; its completion value does not cross the
        // contract, so it returns undefined. An error comes back as the marker text, which the prelude throws.
        realm.DefineGlobal("__test262EvalScript", new ScriptFunction(arguments =>
        {
            var id = arguments.Count > 0 && arguments[0] is double number ? (int)number : 0;
            var code = arguments.Count > 1 ? arguments[1]?.ToString() ?? string.Empty : string.Empty;
            var result = realms[id].Evaluate(new ScriptSource(code, "evalScript.js"));
            return result.Error is { } error
                ? ErrorMarker + (error.Name ?? "Error") + ":" + MessageOnly(error)
                : null;
        }));
    }

    /// <summary>
    /// The host side of <c>$262.agent</c> in the main realm (#1469): broadcast takes the buffer the prelude left in
    /// <c>__test262Broadcast</c> by its handle and hands its structured clone to the agents.
    /// </summary>
    private static void DefineAgentFunctions(IScriptRealm realm, Agents agents)
    {
        realm.DefineGlobal("__test262AgentStart", new ScriptFunction(arguments =>
        {
            agents.Start(arguments.Count > 0 ? arguments[0]?.ToString() ?? string.Empty : string.Empty);
            return null;
        }));
        realm.DefineGlobal("__test262AgentBroadcast", new ScriptFunction(arguments =>
        {
            var handle = realm.EvaluateValue("globalThis.__test262Broadcast", new ScriptValueOptions()).Result;
            if (handle.Value?.ObjectId is not { } id)
            {
                return ErrorMarker + "TypeError:" + (handle.Exception?.Message ?? "broadcast needs a SharedArrayBuffer");
            }

            try
            {
                agents.Broadcast(realm.Serialize(new ScriptArgument(ObjectId: id)), arguments.Count > 0 && arguments[0] is double n ? n : 0);
                return null;
            }
            catch (Dom.DomException error)
            {
                return ErrorMarker + "TypeError:" + error.Message;
            }
            finally
            {
                realm.ReleaseObject(id);
            }
        }));
        realm.DefineGlobal("__test262AgentGetReport", new ScriptFunction(_ => agents.GetReport()));
        realm.DefineGlobal("__test262AgentSleep", new ScriptFunction(arguments =>
        {
            Agents.Sleep(arguments.Count > 0 && arguments[0] is double ms ? ms : 0);
            return null;
        }));
        realm.DefineGlobal("__test262AgentNow", new ScriptFunction(_ => Agents.MonotonicNow()));
    }

    private string Harness(string name)
    {
        lock (_harnessLock)
        {
            if (!_harness.TryGetValue(name, out var text))
            {
                text = File.ReadAllText(Path.Combine(harnessFolder, name));
                _harness[name] = text;
            }

            return text;
        }
    }

    private static string MessageOnly(ScriptError error) =>
        error.Name is { } name && error.Message.StartsWith(name + ": ", StringComparison.Ordinal)
            ? error.Message[(name.Length + 2)..]
            : error.Message;

    private static string OneLine(string text)
    {
        var line = text.ReplaceLineEndings(" ").Replace('\t', ' ');
        return line.Length > 200 ? line[..200].ToString(CultureInfo.InvariantCulture) + "…" : line;
    }
}
