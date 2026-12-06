using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The exception-handling files of the vendored spec suite (tests/data/wasm-spec/core, and the legacy form's in
/// tests/data/wasm-spec/legacy), run against the compiler through the WAST reader of ManagedWebEngine.Wasm.Text. A module
/// that fails as unsupported for a feature of a later ticket (threads) is skipped with every command on it; anything else
/// must pass.
/// </summary>
public sealed class ExceptionHandlingSpecTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files() => [
        "core/tag.wast", "core/throw.wast", "core/throw_ref.wast", "core/try_table.wast",
        "legacy/rethrow.wast", "legacy/throw.wast", "legacy/try_catch.wast", "legacy/try_delegate.wast",
    ];

    [Theory]
    [MemberData(nameof(Files))]
    public void The_spec_tests_pass(string file)
    {
        var runner = new SpecRunner("exception handling");
        runner.Run(WastReader.Read(File.ReadAllText(Path.Combine(SpecRunner.SuiteFolder, file))));

        foreach (var skipped in runner.Skipped)
        {
            output.WriteLine($"skipped: {skipped}");
        }

        output.WriteLine($"{runner.Passed} passed, {runner.Skipped.Count} skipped");
        Assert.Empty(runner.Failures);
        Assert.True(runner.Passed > 0);
    }
}
