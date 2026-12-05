using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The files of the threads proposal in the vendored spec suite (tests/data/wasm-spec/proposals/threads: atomics, wait and
/// notify, shared memories in imports and exports), run against the compiler like the other spec files. The vendored
/// files have no thread blocks; the two-thread cases are in the contract tests (WasmEngineContract). Its "spectest" imports
/// are the reference interpreter's.
/// </summary>
public sealed class ThreadsSpecTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files() => ["atomic.wast", "exports.wast", "imports.wast"];

    [Theory]
    [MemberData(nameof(Files))]
    public void The_spec_tests_pass(string file)
    {
        var spectest = new Dictionary<string, IWasmExtern?>(StringComparer.Ordinal);
        var runner = new SpecRunner("threads", (engine, name) =>
            spectest.TryGetValue(name, out var known) ? known : spectest[name] = Spectest(engine, name));
        var commands = WastReader.Read(File.ReadAllText(Path.Combine(SpecRunner.SuiteFolder, "proposals", "threads", file)));
        // The proposal's imports.wast keeps the rule before WebAssembly 2.0 that a module has at most one table; core 2.0
        // (reference types) allows several, as core/imports.wast does. Those assertions are left out, as the README of the
        // suite leaves out the proposal's memory.wast for the same reason.
        var superseded = commands.OfType<WastAssertInvalid>().Where(c => c.Message == "multiple tables").ToList();
        runner.Run(commands.Except(superseded));
        foreach (var left in superseded)
        {
            output.WriteLine($"left out: line {left.Line}, \"multiple tables\" (valid since WebAssembly 2.0)");
        }

        foreach (var skipped in runner.Skipped)
        {
            output.WriteLine($"skipped: {skipped}");
        }

        output.WriteLine($"{runner.Passed} passed, {runner.Skipped.Count} skipped");
        Assert.Empty(runner.Failures);
        Assert.True(runner.Passed > 0);
    }

    /// <summary>The "spectest" module of the reference interpreter: its globals, table, memories and print functions; also used by
    /// <see cref="GcSpecTests"/>.</summary>
    internal static IWasmExtern? Spectest(IWasmEngine engine, string name)
    {
        WasmFunctionType Print(params WasmValueType[] parameters) => new(parameters, []);
        IWasmFunction Function(WasmFunctionType type) => engine.CreateFunction(type, (_, _) => { });
        return name switch
        {
            "global_i32" => engine.CreateGlobal(new WasmGlobalType(WasmValueType.I32, false), WasmValue.I32(666)),
            "global_i64" => engine.CreateGlobal(new WasmGlobalType(WasmValueType.I64, false), WasmValue.I64(666)),
            "global_f32" => engine.CreateGlobal(new WasmGlobalType(WasmValueType.F32, false), WasmValue.F32(666.6f)),
            "global_f64" => engine.CreateGlobal(new WasmGlobalType(WasmValueType.F64, false), WasmValue.F64(666.6)),
            "table" => engine.CreateTable(new WasmTableType(WasmValueType.FuncRef, new WasmLimits(10, 20)),
                WasmValue.Reference(WasmValueType.FuncRef, null)),
            "memory" => engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2))),
            "shared_memory" => engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2), Shared: true)),
            "print" => Function(Print()),
            "print_i32" => Function(Print(WasmValueType.I32)),
            "print_i64" => Function(Print(WasmValueType.I64)),
            "print_f32" => Function(Print(WasmValueType.F32)),
            "print_f64" => Function(Print(WasmValueType.F64)),
            "print_i32_f32" => Function(Print(WasmValueType.I32, WasmValueType.F32)),
            "print_f64_f64" => Function(Print(WasmValueType.F64, WasmValueType.F64)),
            _ => null,
        };
    }
}
