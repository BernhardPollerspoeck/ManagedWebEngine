namespace ManagedWebEngine.Wasm.Text.Tests;

/// <summary>Reads every vendored file of the WebAssembly spec test suite (tests/data/wasm-spec).</summary>
public sealed class SpecSuiteTests
{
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

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(SuiteFolder, "*.wast", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetRelativePath(SuiteFolder, file).Replace('\\', '/'));
        }

        return data;
    }

    [Fact]
    public void The_suite_is_vendored()
    {
        Assert.True(Files().Count > 150);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_file_is_read_and_every_quoted_malformed_module_is_reported(string file)
    {
        var commands = WastReader.Read(File.ReadAllText(Path.Combine(SuiteFolder, file)));

        Assert.NotEmpty(commands);
        foreach (var command in Flatten(commands))
        {
            switch (command)
            {
                case WastAssertMalformed { Module.Kind: WastModuleKind.Quote } malformed:
                    Assert.True(malformed.Module.IsMalformed, $"line {malformed.Line}: expected malformed ({malformed.Message}): {malformed.Module.Text}");
                    break;
                case WastModuleCommand module:
                    Assert.NotNull(module.Module.Bytes);
                    break;
            }
        }
    }

    internal static IEnumerable<WastCommand> Flatten(IEnumerable<WastCommand> commands) =>
        commands.SelectMany(c => c is WastThread t ? Flatten(t.Commands).Prepend(c) : [c]);
}
