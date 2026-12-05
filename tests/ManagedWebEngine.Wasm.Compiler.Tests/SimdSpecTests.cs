using System.Buffers.Binary;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// Runs the SIMD files of the vendored spec suite (tests/data/wasm-spec/core/simd_*.wast) through the WAT parser and the
/// WAST reader of tests/ManagedWebEngine.Wasm.Text against the compiler: modules, register, assert_return (with NaN
/// patterns per lane), assert_trap, assert_invalid and the binary assert_malformed. Quoted malformed modules are text the
/// parser already rejects, so the engine never sees them.
/// </summary>
public sealed class SimdSpecTests
{
    private static string CoreFolder
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ManagedWebEngine.slnx")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("repository root"), "tests", "data", "wasm-spec", "core");
        }
    }

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(CoreFolder, "simd_*.wast").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }

    [Fact]
    public void The_simd_files_are_vendored() => Assert.True(Files().Count >= 50);

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_command_passes(string file)
    {
        var failures = new Runner().Run(WastReader.Read(File.ReadAllText(Path.Combine(CoreFolder, file))));

        Assert.True(failures.Count == 0, $"{failures.Count} failures in {file}:\n" + string.Join("\n", failures.Take(20)));
    }

    private sealed class Runner
    {
        private readonly WasmCompilerEngine _engine = new();
        private readonly Dictionary<string, IWasmInstance> _named = [];
        private readonly Dictionary<string, IWasmInstance> _registered = [];
        private readonly List<string> _failures = [];
        private IWasmInstance? _current;

        public List<string> Run(IReadOnlyList<WastCommand> commands)
        {
            foreach (var command in commands)
            {
                try
                {
                    Execute(command);
                }
                catch (Exception e)
                {
                    _failures.Add($"line {command.Line}: {e.GetType().Name}: {e.Message}");
                }
            }

            return _failures;
        }

        private void Fail(int line, string message) => _failures.Add($"line {line}: {message}");

        private void Execute(WastCommand command)
        {
            switch (command)
            {
                case WastModuleCommand { Module: var module }:
                    _current = Instantiate(module.Bytes!);
                    if (module.Name is { } name)
                    {
                        _named[name] = _current;
                    }

                    break;
                case WastRegister register:
                    _registered[register.As] = register.Module is { } m ? _named[m] : _current!;
                    break;
                case WastActionCommand action:
                    Perform(action.Action);
                    break;
                case WastAssertReturn assert:
                {
                    var actual = Perform(assert.Action);
                    if (actual.Length != assert.Results.Count)
                    {
                        Fail(assert.Line, $"{actual.Length} results, {assert.Results.Count} expected");
                        break;
                    }

                    for (var i = 0; i < actual.Length; i++)
                    {
                        if (!assert.Results[i].Alternatives.Any(expected => Matches(actual[i], expected)))
                        {
                            Fail(assert.Line, $"{assert.Action.Name}: result {i} is {actual[i]}");
                        }
                    }

                    break;
                }

                case WastAssertTrap { Action: { } action } trap:
                    try
                    {
                        Perform(action);
                        Fail(trap.Line, $"no trap, expected \"{trap.Message}\"");
                    }
                    catch (WasmRuntimeError)
                    {
                    }

                    break;
                case WastAssertTrap { Module: { } module } trap:
                    try
                    {
                        Instantiate(module.Bytes!);
                        Fail(trap.Line, $"no trap, expected \"{trap.Message}\"");
                    }
                    catch (WasmRuntimeError)
                    {
                    }

                    break;
                case WastAssertInvalid invalid:
                    ExpectCompileError(invalid.Module, invalid.Line, invalid.Message, WasmCompileErrorKind.Invalid);
                    break;
                case WastAssertMalformed { Module.IsMalformed: false } malformed:
                    ExpectCompileError(malformed.Module, malformed.Line, malformed.Message, WasmCompileErrorKind.Malformed);
                    break;
                case WastAssertMalformed:
                    break;
                default:
                    Fail(command.Line, $"unexpected command {command.GetType().Name}");
                    break;
            }
        }

        private void ExpectCompileError(WastModule module, int line, string message, WasmCompileErrorKind kind)
        {
            var error = _engine.Validate(module.Bytes!);
            if (error is null)
            {
                Fail(line, $"compiled, expected {kind} \"{message}\"");
            }
            else if (error.Kind != kind)
            {
                Fail(line, $"{error.Kind} \"{error.Message}\", expected {kind} \"{message}\"");
            }
        }

        private IWasmInstance Instantiate(byte[] bytes) =>
            _engine.Instantiate(_engine.Compile(bytes), import =>
                _registered.TryGetValue(import.Module, out var instance) && instance.Exports.TryGetValue(import.Name, out var value) ? value : null);

        private WasmValue[] Perform(WastAction action)
        {
            var instance = action.Module is { } name ? _named[name] : _current!;
            var export = instance.Exports[action.Name];
            return action switch
            {
                WastInvoke invoke => ((IWasmFunction)export).Invoke([.. invoke.Arguments.Select(ToValue)]),
                _ => [((IWasmGlobal)export).Value],
            };
        }

        private static WasmValue ToValue(WastValue value) => value.Kind switch
        {
            "i32" => WasmValue.I32(BinaryPrimitives.ReadInt32LittleEndian(value.Bits)),
            "i64" => WasmValue.I64(BinaryPrimitives.ReadInt64LittleEndian(value.Bits)),
            "f32" => WasmValue.F32(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(value.Bits))),
            "f64" => WasmValue.F64(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(value.Bits))),
            "v128" => WasmValue.V128(BinaryPrimitives.ReadInt64LittleEndian(value.Bits), BinaryPrimitives.ReadInt64LittleEndian(value.Bits.AsSpan(8))),
            _ => throw new NotSupportedException($"value kind {value.Kind}"),
        };

        private static bool Matches(WasmValue actual, WastValue expected)
        {
            switch (expected.Kind)
            {
                case "f32" when expected.Pattern is { } pattern:
                    return actual.Type == WasmValueType.F32 && FloatMatches(actual.Bits, 4, pattern);
                case "f64" when expected.Pattern is { } pattern:
                    return actual.Type == WasmValueType.F64 && FloatMatches(actual.Bits, 8, pattern);
                case "v128" when expected.LanePatterns is { } patterns:
                {
                    if (actual.Type != WasmValueType.V128)
                    {
                        return false;
                    }

                    var (low, high) = actual.AsV128();
                    var bytes = new byte[16];
                    BinaryPrimitives.WriteInt64LittleEndian(bytes, low);
                    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), high);
                    var size = 16 / patterns.Count;
                    for (var i = 0; i < patterns.Count; i++)
                    {
                        var lane = bytes.AsSpan(i * size, size);
                        var ok = patterns[i] is { } lanePattern
                            ? FloatMatches(size == 4 ? BinaryPrimitives.ReadInt32LittleEndian(lane) : BinaryPrimitives.ReadInt64LittleEndian(lane), size, lanePattern)
                            : lane.SequenceEqual(expected.Bits.AsSpan(i * size, size));
                        if (!ok)
                        {
                            return false;
                        }
                    }

                    return true;
                }

                default:
                    return actual.Equals(ToValue(expected));
            }
        }

        private static bool FloatMatches(long bits, int size, string pattern)
        {
            var (exponent, quiet, all) = size == 4 ? (0x7F800000L, 0x00400000L, 0x7FFFFFFFL) : (0x7FF0000000000000L, 0x0008000000000000L, long.MaxValue);
            var magnitude = bits & all;
            return pattern == "nan:canonical" ? magnitude == (exponent | quiet) : (magnitude & (exponent | quiet)) == (exponent | quiet);
        }
    }
}
