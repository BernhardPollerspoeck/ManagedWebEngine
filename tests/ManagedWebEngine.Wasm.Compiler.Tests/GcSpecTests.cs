using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The GC, function-references and tail-call files of the vendored spec suite (tests/data/wasm-spec/core), run against
/// the compiler with <see cref="SpecRunner"/>. A module that fails as unsupported for a
/// feature of a later ticket is skipped with every command on it; anything else must pass.
/// </summary>
public sealed class GcSpecTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files() =>
    [
        // GC.
        "array.wast", "array_copy.wast", "array_fill.wast", "array_init_data.wast", "array_init_elem.wast", "array_new_data.wast",
        "array_new_elem.wast", "binary-gc.wast", "br_on_cast.wast", "br_on_cast_fail.wast", "extern.wast", "i31.wast", "ref_cast.wast",
        "ref_eq.wast", "ref_test.wast", "struct.wast", "type-canon.wast", "type-equivalence.wast", "type-rec.wast", "type-subtyping.wast",
        // Typed function references.
        "br_on_non_null.wast", "br_on_null.wast", "call_ref.wast", "local_init.wast", "ref_as_non_null.wast", "table-sub.wast",
        // Tail calls.
        "return_call.wast", "return_call_indirect.wast", "return_call_ref.wast",
    ];

    [Theory]
    [MemberData(nameof(Files))]
    public void The_spec_tests_pass(string file)
    {
        var spectest = new Dictionary<string, IWasmExtern?>(StringComparer.Ordinal);
        var runner = new SpecRunner("gc", (engine, name) =>
            spectest.TryGetValue(name, out var known) ? known : spectest[name] = ThreadsSpecTests.Spectest(engine, name));
        runner.Run(WastReader.Read(File.ReadAllText(Path.Combine(SpecRunner.SuiteFolder, "core", file))));

        foreach (var skipped in runner.Skipped)
        {
            output.WriteLine($"skipped: {skipped}");
        }

        output.WriteLine($"{runner.Passed} passed, {runner.Skipped.Count} skipped");
        Assert.Empty(runner.Failures);
        Assert.True(runner.Passed > 0);
    }
}
