namespace ManagedWebEngine.Wasm.Text.Tests;

/// <summary>The binary modules of the suite that have a text twin: a text module of the same file that describes the same
/// module with the same encoding choices. (The suite's other binary modules after a text module are deliberate encoding
/// variations, e.g. another element segment flag for the same segment, or binary-only tests.)</summary>
public sealed class BinaryTwinTests
{
    public static TheoryData<string, int> Twins() => new()
    {
        { "core/elem.wast", 273 }, { "core/elem.wast", 290 }, { "core/elem.wast", 324 }, { "core/elem.wast", 341 },
        { "core/elem.wast", 357 }, { "core/elem.wast", 440 }, { "core/elem.wast", 456 }, { "core/elem.wast", 474 },
        { "core/elem.wast", 491 }, { "core/elem.wast", 525 }, { "core/elem.wast", 546 }, { "core/data.wast", 356 },
    };

    [Theory]
    [MemberData(nameof(Twins))]
    public void The_encoder_produces_the_bytes_of_the_binary_twin(string file, int line)
    {
        var commands = WastReader.Read(File.ReadAllText(Path.Combine(SpecSuiteTests.SuiteFolder, file)));
        var modules = commands.Select(c => c switch
        {
            WastModuleCommand m => m.Module,
            WastAssertInvalid a => a.Module,
            WastAssertUnlinkable a => a.Module,
            WastAssertTrap { Module: { } m } => m,
            _ => null,
        }).OfType<WastModule>().ToList();
        var binary = Assert.Single(modules, m => m.Kind == WastModuleKind.Binary && m.Line == line);

        Assert.Contains(modules, m => m.Kind == WastModuleKind.Text && m.Bytes!.AsSpan().SequenceEqual(binary.Bytes));
    }
}
