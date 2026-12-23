using System.Collections.Concurrent;
using System.Diagnostics;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// <c>$262.agent</c> of one test run (#1469, INTERPRETING.md "Agents"): each <c>start</c> runs its source in a realm of its own
/// on a thread of its own; <c>broadcast</c> hands the structured clone of a SharedArrayBuffer (<see cref="IScriptRealm.Serialize"/>
/// of the main realm, received with <see cref="IScriptRealm.Invoke"/> as a message callback's argument) and a number to every
/// agent that called <c>receiveBroadcast</c> and waits until each has taken it; <c>report</c> queues a string the main realm
/// reads with <c>getReport</c>. Agents end after their broadcast callback and its jobs, or with the time limit.
/// </summary>
internal sealed class Agents(IScriptEngine engine, ScriptLimits limits, string url) : IDisposable
{
    /// <summary>How long a broadcast waits for the agents to take it, and the end of the run for them to finish.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>The agent side of <c>$262</c>, from the host functions <see cref="Start"/> defines.</summary>
    private const string AgentPrelude = """
        (function (global) {
          var receive = global.__agentReceive, report = global.__agentReport, leaving = global.__agentLeaving;
          var sleep = global.__agentSleep, now = global.__agentNow;
          delete global.__agentReceive; delete global.__agentReport; delete global.__agentLeaving; delete global.__agentSleep; delete global.__agentNow;
          var agent = {
            receiveBroadcast: function (callback) { receive(callback); },
            report: function (value) { report(String(value)); },
            leaving: function () { leaving(); },
            sleep: function (ms) { sleep(Number(ms)); },
            monotonicNow: function () { return now(); }
          };
          Object.defineProperty(global, '$262', { value: { agent: agent, global: global }, writable: true, configurable: true });
        })(globalThis);
        """;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private readonly List<Agent> _agents = [];
    private readonly ConcurrentQueue<string> _reports = new();

    public static double MonotonicNow() => Clock.Elapsed.TotalMilliseconds;

    public static void Sleep(double milliseconds) => Thread.Sleep(TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)));

    /// <summary>Whether the test started an agent.</summary>
    public bool Any
    {
        get
        {
            lock (_agents)
            {
                return _agents.Count > 0;
            }
        }
    }

    /// <summary>The next report of an agent, or null when none is waiting.</summary>
    public string? GetReport() => _reports.TryDequeue(out var report) ? report : null;

    /// <summary>Starts an agent with <paramref name="source"/>; it waits for a broadcast once it asked for one.</summary>
    public void Start(string source)
    {
        var agent = new Agent();
        lock (_agents)
        {
            _agents.Add(agent);
        }

        agent.Thread = new Thread(() => Run(agent, source)) { IsBackground = true, Name = "test262 agent" };
        agent.Thread.Start();
        // As in the hosts test262 targets: start returns once the agent's script ran, so its receiveBroadcast is registered.
        agent.Started.Wait(Patience);
    }

    /// <summary>Hands <paramref name="data"/> and <paramref name="id"/> to every agent waiting for a broadcast; waits until each took it.</summary>
    public void Broadcast(StructuredData data, double id)
    {
        List<Agent> receivers;
        lock (_agents)
        {
            receivers = _agents.Where(agent => agent.Callback is not null && !agent.Received.IsSet).ToList();
        }

        foreach (var agent in receivers)
        {
            agent.Message.TryAdd((data, id));
        }

        foreach (var agent in receivers)
        {
            agent.Received.Wait(Patience);
        }
    }

    private void Run(Agent agent, string source)
    {
        var host = new RunnerHost();
        using var realm = engine.CreateRealm(new ScriptRealmOptions(url, host) { Limits = limits, CrossOriginIsolated = true });
        try
        {
            realm.DefineGlobal("__agentReceive", new ScriptFunction(arguments =>
            {
                agent.Callback = arguments.Count > 0 ? arguments[0] as ScriptCallback : null;
                return null;
            }));
            realm.DefineGlobal("__agentReport", new ScriptFunction(arguments =>
            {
                _reports.Enqueue(arguments.Count > 0 ? arguments[0]?.ToString() ?? string.Empty : string.Empty);
                return null;
            }));
            realm.DefineGlobal("__agentLeaving", new ScriptFunction(_ =>
            {
                agent.Leaving = true;
                return null;
            }));
            realm.DefineGlobal("__agentSleep", new ScriptFunction(arguments =>
            {
                Sleep(arguments.Count > 0 && arguments[0] is double ms ? ms : 0);
                return null;
            }));
            realm.DefineGlobal("__agentNow", new ScriptFunction(_ => MonotonicNow()));
            var prelude = realm.Evaluate(new ScriptSource(AgentPrelude, "test262-agent-prelude.js"));
            var script = prelude.Error is null ? realm.Evaluate(new ScriptSource(source, "agent.js")) : prelude;
            if (script.Error is { } scriptError)
            {
                _reports.Enqueue("agent error: " + scriptError.Message);
                return;
            }

            agent.Started.Set();
            if (agent.Callback is not { } callback || !agent.Message.TryTake(out var message, Patience))
            {
                return;
            }

            agent.Received.Set();
            if (realm.Invoke(callback, [message.Data, message.Id]).Error is { } error)
            {
                _reports.Enqueue("agent error: " + error.Message);
                return;
            }

            // Its jobs, and while it has not said it is leaving it waits for more: a notify of another thread may still
            // settle one of its waitAsync promises.
            var deadline = MonotonicNow() + (limits.Timeout ?? Patience).TotalMilliseconds;
            while (MonotonicNow() < deadline)
            {
                if (host.Next() is not { } next)
                {
                    if (agent.Leaving)
                    {
                        break;
                    }

                    Thread.Sleep(1);
                    continue;
                }

                if (realm.Invoke(next).Error is { } jobError)
                {
                    _reports.Enqueue("agent error: " + jobError.Message);
                    return;
                }
            }
        }
        finally
        {
            agent.Started.Set();
            agent.Received.Set();
        }
    }

    /// <summary>Waits for the agents to end (an agent blocked for ever ends with its realm's time limit).</summary>
    public void Dispose()
    {
        lock (_agents)
        {
            foreach (var agent in _agents)
            {
                agent.Thread?.Join(Patience);
                agent.Started.Dispose();
                agent.Received.Dispose();
                agent.Message.Dispose();
            }
        }
    }

    private sealed class Agent
    {
        public Thread? Thread;

        public volatile ScriptCallback? Callback;

        public volatile bool Leaving;

        public ManualResetEventSlim Started { get; } = new();

        public ManualResetEventSlim Received { get; } = new();

        public BlockingCollection<(StructuredData Data, double Id)> Message { get; } = new(1);
    }
}
