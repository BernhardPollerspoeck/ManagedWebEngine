using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>One assertion of a script and whether it passed; Note says what happened instead.</summary>
internal sealed record AssertionResult(int Line, string Command, bool Passed, string? Note);

/// <summary>
/// The outcome of one script: its assertions, the quoted modules that only the text format rejects (they test the text
/// parser, not the engine, and are not counted), and the first failure of a command that is no assertion.
/// </summary>
internal sealed class ScriptOutcome
{
    private readonly Lock _lock = new();

    public List<AssertionResult> Assertions { get; } = [];

    public int TextFormatOnly { get; private set; }

    public string? SetupFailure { get; private set; }

    public int Passed => Assertions.Count(a => a.Passed);

    public int Total => Assertions.Count;

    /// <summary>The first failed assertion and the first failed command that is no assertion (often the cause).</summary>
    public string Note
    {
        get
        {
            var failed = Assertions.FirstOrDefault(a => !a.Passed) is { } first ? $"line {first.Line}: {first.Command}: {first.Note}" : null;
            var setup = SetupFailure != null ? $"first failed command: {SetupFailure}" : null;
            return string.Join("; ", new[] { failed, setup }.OfType<string>());
        }
    }

    public void Add(AssertionResult result)
    {
        lock (_lock)
        {
            Assertions.Add(result);
        }
    }

    public void AddTextFormatOnly()
    {
        lock (_lock)
        {
            TextFormatOnly++;
        }
    }

    public void Fail(int line, string what)
    {
        lock (_lock)
        {
            SetupFailure ??= $"line {line}: {what}";
        }
    }

    public void Merge(ScriptOutcome other)
    {
        lock (_lock)
        {
            Assertions.AddRange(other.Assertions);
            TextFormatOnly += other.TextFormatOnly;
            SetupFailure ??= other.SetupFailure;
        }
    }
}

/// <summary>
/// Runs spec test scripts (.wast) against <see cref="IWasmEngine"/>: modules, definitions and instances, register,
/// actions, every assertion kind and thread blocks. A call or instantiation that runs longer than the time limit is
/// stopped through the contract's interrupt and fails.
/// </summary>
internal sealed class WastRunner(IWasmEngine engine, TimeSpan timeLimit)
{
    /// <summary>The stack of the threads that run scripts and thread blocks.</summary>
    public const int StackSize = 64 * 1024 * 1024;

    public ScriptOutcome Run(string script)
    {
        var outcome = new ScriptOutcome();
        IReadOnlyList<WastCommand> commands;
        try
        {
            commands = WastReader.Read(script);
        }
        catch (Exception exception)
        {
            outcome.Fail(0, $"script not read: {exception.Message}");
            return outcome;
        }

        var state = new ScriptState(SpecTestModule.Create(engine), new WasmInterrupt());
        RunCommands(commands, state, outcome);
        foreach (var name in state.Threads.Keys.ToArray())
        {
            Wait(state, name, outcome);
        }

        return outcome;
    }

    private void RunCommands(IEnumerable<WastCommand> commands, ScriptState state, ScriptOutcome outcome)
    {
        foreach (var command in commands)
        {
            try
            {
                RunCommand(command, state, outcome);
            }
            catch (Exception exception)
            {
                outcome.Fail(command.Line, $"{Name(command)}: {ErrorKinds.Describe(exception)}");
            }
        }
    }

    private void RunCommand(WastCommand command, ScriptState state, ScriptOutcome outcome)
    {
        switch (command)
        {
            case WastModuleCommand { Module: var module, IsDefinition: var isDefinition }:
                if (module.Name != null)
                {
                    state.Instances.Remove(module.Name);
                }

                state.Current = null;
                var compiled = engine.Compile(Bytes(module));
                if (isDefinition)
                {
                    state.Definitions[module.Name ?? string.Empty] = compiled;
                    state.LastDefinition = compiled;
                    break;
                }

                state.Current = Instantiate(compiled, state);
                if (module.Name != null)
                {
                    state.Instances[module.Name] = state.Current;
                }

                break;
            case WastModuleInstance instance:
                {
                    state.Current = null;
                    var definition = instance.Definition == null ? state.LastDefinition : state.Definitions.GetValueOrDefault(instance.Definition);
                    state.Current = Instantiate(definition ?? throw new InvalidOperationException("no module definition"), state);
                    if (instance.Instance != null)
                    {
                        state.Instances[instance.Instance] = state.Current;
                    }

                    break;
                }
            case WastRegister register:
                state.Registered[register.As] = Find(state, register.Module);
                break;
            case WastActionCommand action:
                Perform(action.Action, state);
                break;
            case WastThread thread:
                {
                    var child = new ScriptState(state.SpecTest, state.Interrupt);
                    foreach (var shared in thread.SharedModules)
                    {
                        child.Instances[shared] = Find(state, shared);
                    }

                    var childOutcome = new ScriptOutcome();
                    var worker = new Thread(() => RunCommands(thread.Commands, child, childOutcome), StackSize) { IsBackground = true };
                    worker.Start();
                    state.Threads[thread.Name ?? string.Empty] = (worker, childOutcome);
                    break;
                }
            case WastWait wait:
                Wait(state, wait.Thread ?? string.Empty, outcome);
                break;
            case WastAssertMalformed { Module.Kind: WastModuleKind.Quote }:
                // Malformed text: the text parser rejects it, the engine never sees it.
                outcome.AddTextFormatOnly();
                break;
            default:
                var (passed, note) = Assert(command, state);
                outcome.Add(new AssertionResult(command.Line, Name(command), passed, passed ? null : note));
                break;
        }
    }

    private (bool Passed, string? Note) Assert(WastCommand command, ScriptState state)
    {
        try
        {
            switch (command)
            {
                case WastAssertReturn assert:
                    {
                        var actual = Perform(assert.Action, state);
                        if (actual.Length != assert.Results.Count)
                        {
                            return (false, $"expected {assert.Results.Count} results, got {actual.Length}");
                        }

                        for (var i = 0; i < actual.Length; i++)
                        {
                            if (!ValueMatcher.Matches(actual[i], assert.Results[i]))
                            {
                                var expected = string.Join(" or ", assert.Results[i].Alternatives.Select(ValueMatcher.Describe));
                                return (false, $"result {i}: expected {expected}, got {ValueMatcher.Describe(actual[i])}");
                            }
                        }

                        return (true, null);
                    }
                case WastAssertTrap { Action: { } action } assert:
                    Perform(action, state);
                    return (false, $"expected trap \"{assert.Message}\", returned");
                case WastAssertTrap { Module: { } module } assert:
                    Instantiate(engine.Compile(Bytes(module)), state);
                    return (false, $"expected trap \"{assert.Message}\", instantiated");
                case WastAssertExhaustion assert:
                    Perform(assert.Action, state);
                    return (false, "expected call stack exhaustion, returned");
                case WastAssertException assert:
                    Perform(assert.Action, state);
                    return (false, "expected an exception, returned");
                case WastAssertMalformed assert:
                    engine.Compile(Bytes(assert.Module));
                    return (false, $"expected malformed \"{assert.Message}\", compiled");
                case WastAssertInvalid assert:
                    engine.Compile(Bytes(assert.Module));
                    return (false, $"expected invalid \"{assert.Message}\", compiled");
                case WastAssertUnlinkable assert:
                    Instantiate(engine.Compile(Bytes(assert.Module)), state);
                    return (false, $"expected unlinkable \"{assert.Message}\", instantiated");
                default:
                    return (false, $"unknown command {command.GetType().Name}");
            }
        }
        catch (Exception exception)
        {
            var passed = (command, exception) switch
            {
                (WastAssertTrap assert, WasmRuntimeError trap) => ErrorKinds.TrapMatches(trap, assert.Message),
                (WastAssertExhaustion, WasmRuntimeError { Trap: WasmTrapKind.CallStackExhausted }) => true,
                (WastAssertException, _) => ErrorKinds.IsWasmException(exception),
                (WastAssertMalformed, WasmCompileError { Kind: WasmCompileErrorKind.Malformed }) => true,
                (WastAssertInvalid, WasmCompileError { Kind: WasmCompileErrorKind.Invalid }) => true,
                (WastAssertUnlinkable, WasmLinkError) => true,
                _ => false,
            };
            return (passed, passed ? null : ErrorKinds.Describe(exception));
        }
    }

    private WasmValue[] Perform(WastAction action, ScriptState state)
    {
        var instance = Find(state, action.Module);
        if (!instance.Exports.TryGetValue(action.Name, out var export))
        {
            throw new InvalidOperationException($"no export \"{action.Name}\"");
        }

        switch (action)
        {
            case WastInvoke invoke:
                {
                    var function = export as IWasmFunction ?? throw new InvalidOperationException($"\"{action.Name}\" is no function");
                    var parameters = function.Type.Parameters;
                    if (parameters.Count != invoke.Arguments.Count)
                    {
                        throw new ArgumentException($"\"{action.Name}\" takes {parameters.Count} arguments, the script passes {invoke.Arguments.Count}");
                    }

                    var arguments = invoke.Arguments.Select((argument, i) => ValueMatcher.ToValue(argument, parameters[i])).ToArray();
                    return Limited(state.Interrupt, () => function.Invoke(arguments));
                }
            default:
                return export is IWasmGlobal global ? [global.Value] : throw new InvalidOperationException($"\"{action.Name}\" is no global");
        }
    }

    private IWasmInstance Instantiate(IWasmModule module, ScriptState state) =>
        Limited(state.Interrupt, () => engine.Instantiate(module, state.Resolve, state.Interrupt));

    /// <summary>Runs <paramref name="work"/>; after the time limit the interrupt stops it (a <see cref="WasmInterruptedError"/>).</summary>
    private T Limited<T>(WasmInterrupt interrupt, Func<T> work)
    {
        var timer = new Timer(_ => interrupt.Request(), null, timeLimit, Timeout.InfiniteTimeSpan);
        try
        {
            return work();
        }
        finally
        {
            using (var done = new ManualResetEvent(false))
            {
                // Waits for a timer callback that is already running, so the reset below is the last word.
                if (timer.Dispose(done))
                {
                    done.WaitOne();
                }
            }

            interrupt.Reset();
        }
    }

    private void Wait(ScriptState state, string name, ScriptOutcome outcome)
    {
        if (!state.Threads.Remove(name, out var entry))
        {
            throw new InvalidOperationException($"no thread {name}");
        }

        if (!entry.Thread.Join(timeLimit * 3))
        {
            state.Interrupt.Request();
            entry.Thread.Join();
            state.Interrupt.Reset();
        }

        outcome.Merge(entry.Outcome);
    }

    private static byte[] Bytes(WastModule module) =>
        module.Bytes ?? throw new InvalidOperationException($"malformed module text: {module.MalformedReason}");

    private static IWasmInstance Find(ScriptState state, string? name) => name == null
        ? state.Current ?? throw new InvalidOperationException("no module")
        : state.Instances.GetValueOrDefault(name) ?? throw new InvalidOperationException($"no module {name}");

    private static string Name(WastCommand command) => command switch
    {
        WastAssertReturn => "assert_return",
        WastAssertTrap => "assert_trap",
        WastAssertExhaustion => "assert_exhaustion",
        WastAssertException => "assert_exception",
        WastAssertMalformed => "assert_malformed",
        WastAssertInvalid => "assert_invalid",
        WastAssertUnlinkable => "assert_unlinkable",
        WastModuleCommand or WastModuleInstance => "module",
        WastRegister => "register",
        WastActionCommand => "action",
        WastThread => "thread",
        WastWait => "wait",
        _ => command.GetType().Name,
    };

    /// <summary>The modules of a script (or of one of its threads).</summary>
    private sealed class ScriptState(Dictionary<string, IWasmExtern> specTest, WasmInterrupt interrupt)
    {
        public Dictionary<string, IWasmExtern> SpecTest { get; } = specTest;

        public WasmInterrupt Interrupt { get; } = interrupt;

        public Dictionary<string, IWasmInstance> Instances { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, IWasmModule> Definitions { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, IWasmInstance> Registered { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (Thread Thread, ScriptOutcome Outcome)> Threads { get; } = new(StringComparer.Ordinal);

        public IWasmInstance? Current { get; set; }

        public IWasmModule? LastDefinition { get; set; }

        /// <summary>An import: a registered module's export, else the spectest module's.</summary>
        public IWasmExtern? Resolve(WasmImportDescriptor import)
        {
            if (Registered.TryGetValue(import.Module, out var instance))
            {
                return instance.Exports.GetValueOrDefault(import.Name);
            }

            return import.Module == "spectest" ? SpecTest.GetValueOrDefault(import.Name) : null;
        }
    }
}
