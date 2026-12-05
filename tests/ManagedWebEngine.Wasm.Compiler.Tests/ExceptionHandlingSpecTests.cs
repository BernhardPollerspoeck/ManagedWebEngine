using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The exception-handling files of the vendored spec suite (tests/data/wasm-spec/core), run against the compiler through
/// the WAST reader of ManagedWebEngine.Wasm.Text. A module that fails as unsupported for a feature of a later ticket (threads,
/// the legacy form) is skipped with every command on it; anything else must pass.
/// </summary>
public sealed class ExceptionHandlingSpecTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files() => ["tag.wast", "throw.wast", "throw_ref.wast", "try_table.wast"];

    [Theory]
    [MemberData(nameof(Files))]
    public void The_spec_tests_pass(string file)
    {
        var runner = new Runner();
        runner.Run(WastReader.Read(File.ReadAllText(Path.Combine(SuiteFolder, "core", file))));

        foreach (var skipped in runner.Skipped)
        {
            output.WriteLine($"skipped: {skipped}");
        }

        output.WriteLine($"{runner.Passed} passed, {runner.Skipped.Count} skipped");
        Assert.Empty(runner.Failures);
        Assert.True(runner.Passed > 0);
    }

    internal static string SuiteFolder
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ManagedWebEngine.slnx")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("repository root"), "tests", "data", "wasm-spec");
        }
    }

    /// <summary>Runs a spec script; also used by <see cref="GcSpecTests"/>.</summary>
    internal sealed class Runner
    {
        private readonly WasmCompilerEngine _engine = new();
        private readonly Dictionary<string, IWasmInstance?> _named = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IWasmInstance> _registered = new(StringComparer.Ordinal);
        private readonly Dictionary<uint, object> _hostReferences = [];
        private IWasmInstance? _current;
        private string? _unsupported;

        public List<string> Failures { get; } = [];

        public List<string> Skipped { get; } = [];

        public int Passed { get; private set; }

        public void Run(IEnumerable<WastCommand> commands)
        {
            foreach (var command in commands)
            {
                try
                {
                    Execute(command);
                }
                catch (Exception e)
                {
                    Failures.Add($"line {command.Line}: {e.GetType().Name}: {e.Message}");
                }
            }
        }

        private void Execute(WastCommand command)
        {
            switch (command)
            {
                case WastModuleCommand { IsDefinition: false } module:
                    _current = null;
                    _unsupported = null;
                    if (Compile(module.Module) is { } compiled)
                    {
                        _current = _engine.Instantiate(compiled, Resolve);
                        Passed++;
                    }
                    else
                    {
                        _unsupported = $"line {module.Line}";
                    }

                    if (module.Module.Name is { } name)
                    {
                        _named[name] = _current;
                    }

                    break;
                case WastRegister register:
                    if (Instance(register.Module) is { } registered)
                    {
                        _registered[register.As] = registered;
                    }

                    break;
                case WastActionCommand action:
                    if (Instance(action.Action.Module) is { } target)
                    {
                        Perform(target, action.Action);
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertReturn assert:
                    if (Instance(assert.Action.Module) is { } returning)
                    {
                        var results = Perform(returning, assert.Action);
                        Check(assert.Results.Count == results.Length, $"{results.Length} results, {assert.Results.Count} expected");
                        for (var i = 0; i < results.Length; i++)
                        {
                            Check(assert.Results[i].Alternatives.Any(expected => Matches(expected, results[i])), $"result {i} is {results[i]}");
                        }

                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertTrap { Action: { } action } trap:
                    if (Instance(action.Module) is { } trapping)
                    {
                        var error = Assert.ThrowsAny<WasmRuntimeError>(() => Perform(trapping, action));
                        Check(error.Message.StartsWith(trap.Message, StringComparison.Ordinal), $"trap \"{error.Message}\", \"{trap.Message}\" expected");
                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertTrap { Module: { } module } trap:
                    if (Compile(module) is { } trappingModule)
                    {
                        Assert.ThrowsAny<WasmRuntimeError>(() => _engine.Instantiate(trappingModule, Resolve));
                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertException exception:
                    if (Instance(exception.Action.Module) is { } throwing)
                    {
                        Assert.Throws<WasmTagException>(() => Perform(throwing, exception.Action));
                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertExhaustion exhaustion:
                    if (Instance(exhaustion.Action.Module) is { } exhausting)
                    {
                        Assert.Throws<WasmExhaustionError>(() => Perform(exhausting, exhaustion.Action));
                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                case WastAssertInvalid invalid:
                    ExpectCompileError(command, invalid.Module, WasmCompileErrorKind.Invalid, invalid.Message);
                    break;
                case WastAssertMalformed malformed:
                    // A quoted module the text parser rejects is malformed text, nothing for the engine.
                    if (!malformed.Module.IsMalformed)
                    {
                        ExpectCompileError(command, malformed.Module, WasmCompileErrorKind.Malformed, malformed.Message);
                    }

                    break;
                case WastAssertUnlinkable unlinkable:
                    if (Compile(unlinkable.Module) is { } unlinkableModule)
                    {
                        Assert.Throws<WasmLinkError>(() => _engine.Instantiate(unlinkableModule, Resolve));
                        Passed++;
                    }
                    else
                    {
                        Skip(command);
                    }

                    break;
                default:
                    throw new NotSupportedException($"The runner does not handle {command.GetType().Name}.");
            }
        }

        /// <summary>The compiled module, or null when it uses a feature of a later ticket.</summary>
        private IWasmModule? Compile(WastModule module)
        {
            try
            {
                return _engine.Compile(module.Bytes!);
            }
            catch (WasmCompileError e) when (e.Kind == WasmCompileErrorKind.Unsupported && e.Feature != "exception handling")
            {
                Skipped.Add($"line {module.Line}: module needs {e.Feature}");
                return null;
            }
        }

        private void ExpectCompileError(WastCommand command, WastModule module, WasmCompileErrorKind kind, string message)
        {
            var error = _engine.Validate(module.Bytes!);
            if (error is { Kind: WasmCompileErrorKind.Unsupported } && error.Feature != "exception handling")
            {
                Skip(command);
                return;
            }

            Check(error is not null, $"{kind} expected ({message}), the module is valid");
            Check(error!.Kind == kind, $"{kind} expected ({message}), {error.Kind}: {error.Reason}");
            Check(message.StartsWith(error.Reason, StringComparison.Ordinal), $"\"{message}\" expected, \"{error.Reason}\"");
            Passed++;
        }

        private IWasmInstance? Instance(string? name) => name is null ? _current : _named.GetValueOrDefault(name);

        private void Skip(WastCommand command) => Skipped.Add($"line {command.Line}: {command.GetType().Name} on the skipped module of {_unsupported ?? "an earlier line"}");

        private Dictionary<string, IWasmExtern>? _spectest;

        private IWasmExtern? Resolve(WasmImportDescriptor import) => import.Module == "spectest"
            ? (_spectest ??= Spectest()).GetValueOrDefault(import.Name)
            : _registered.TryGetValue(import.Module, out var instance) ? instance.Exports.GetValueOrDefault(import.Name) : null;

        /// <summary>The spec interpreter's host module: the print functions, the globals, a table and a memory.</summary>
        private Dictionary<string, IWasmExtern> Spectest()
        {
            WasmHostCallback print = (_, _) => { };
            IWasmFunction Print(params WasmValueType[] parameters) => _engine.CreateFunction(new WasmFunctionType(parameters, []), print);
            return new(StringComparer.Ordinal)
            {
                ["print"] = Print(),
                ["print_i32"] = Print(WasmValueType.I32),
                ["print_i64"] = Print(WasmValueType.I64),
                ["print_f32"] = Print(WasmValueType.F32),
                ["print_f64"] = Print(WasmValueType.F64),
                ["print_i32_f32"] = Print(WasmValueType.I32, WasmValueType.F32),
                ["print_f64_f64"] = Print(WasmValueType.F64, WasmValueType.F64),
                ["global_i32"] = _engine.CreateGlobal(new WasmGlobalType(WasmValueType.I32, false), WasmValue.I32(666)),
                ["global_i64"] = _engine.CreateGlobal(new WasmGlobalType(WasmValueType.I64, false), WasmValue.I64(666)),
                ["global_f32"] = _engine.CreateGlobal(new WasmGlobalType(WasmValueType.F32, false), WasmValue.F32(666.6f)),
                ["global_f64"] = _engine.CreateGlobal(new WasmGlobalType(WasmValueType.F64, false), WasmValue.F64(666.6)),
                ["table"] = _engine.CreateTable(new WasmTableType(WasmValueType.FuncRef, new WasmLimits(10, 20)), WasmValue.FuncRef(null)),
                ["memory"] = _engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2))),
            };
        }

        private WasmValue[] Perform(IWasmInstance instance, WastAction action)
        {
            switch (action)
            {
                case WastInvoke invoke:
                    var function = (IWasmFunction)instance.Exports[invoke.Name];
                    var arguments = invoke.Arguments.Select((a, i) => ToValue(a, function.Type.Parameters[i])).ToArray();
                    return function.Invoke(arguments);
                case WastGet get:
                    return [((IWasmGlobal)instance.Exports[get.Name]).Value];
                default:
                    throw new NotSupportedException(action.GetType().Name);
            }
        }

        private WasmValue ToValue(WastValue value, WasmValueType type) => value.Kind switch
        {
            "i32" => WasmValue.I32(BitConverter.ToInt32(value.Bits)),
            "i64" => WasmValue.I64(BitConverter.ToInt64(value.Bits)),
            "f32" => WasmValue.F32(BitConverter.Int32BitsToSingle(BitConverter.ToInt32(value.Bits))),
            "f64" => WasmValue.F64(BitConverter.Int64BitsToDouble(BitConverter.ToInt64(value.Bits))),
            "ref.null" => WasmValue.Reference(type, null),
            "ref.extern" or "ref.host" => WasmValue.Reference(type, HostReference(value.HostIndex ?? 0)),
            _ => throw new NotSupportedException($"argument {value.Kind}"),
        };

        private object HostReference(uint index) => _hostReferences.TryGetValue(index, out var known) ? known : _hostReferences[index] = new object();

        private bool Matches(WastValue expected, WasmValue actual)
        {
            switch (expected.Kind)
            {
                case "i32":
                    return actual.Type == WasmValueType.I32 && actual.AsI32() == BitConverter.ToInt32(expected.Bits);
                case "i64":
                    return actual.Type == WasmValueType.I64 && actual.AsI64() == BitConverter.ToInt64(expected.Bits);
                case "f32":
                    return actual.Type == WasmValueType.F32 && (expected.Pattern is null
                        ? (int)actual.Bits == BitConverter.ToInt32(expected.Bits)
                        : float.IsNaN(actual.AsF32()) && (expected.Pattern != "nan:canonical" || ((int)actual.Bits & 0x7FFFFFFF) == 0x7FC00000));
                case "f64":
                    return actual.Type == WasmValueType.F64 && (expected.Pattern is null
                        ? actual.Bits == BitConverter.ToInt64(expected.Bits)
                        : double.IsNaN(actual.AsF64()) && (expected.Pattern != "nan:canonical" || (actual.Bits & long.MaxValue) == 0x7FF8000000000000));
                case "ref.null":
                    return actual.Type.IsReference && actual.AsReference() is null;
                case "ref.extern" or "ref.host":
                    return actual.Type.IsReference && (expected.HostIndex is not { } index
                        ? actual.AsReference() is not null
                        : ReferenceEquals(actual.AsReference(), HostReference(index)));
                case "ref.func":
                    return actual.Type.IsReference && actual.AsReference() is IWasmFunction;
                case "ref.exn":
                    return actual.Type.IsReference && actual.AsReference() is WasmTagException;
                case "ref.struct":
                    return actual.Type.IsReference && actual.AsReference() is GcStruct;
                case "ref.array":
                    return actual.Type.IsReference && actual.AsReference() is GcArray;
                case "ref.i31":
                    return actual.Type.IsReference && actual.AsReference() is I31;
                case "ref.eq":
                    return actual.Type.IsReference && actual.AsReference() is GcObject or I31;
                case "ref.any":
                    return actual.Type.IsReference && actual.AsReference() is not null;
                default:
                    throw new NotSupportedException($"result {expected.Kind}");
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
