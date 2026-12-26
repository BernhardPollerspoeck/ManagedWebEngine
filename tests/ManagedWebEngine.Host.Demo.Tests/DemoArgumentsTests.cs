namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>The demo's command line (DemoEngine.ParseArguments): the engine options and the start address.</summary>
public sealed class DemoArgumentsTests
{
    [Theory]
    [InlineData(new string[0], false, true, false, null)]
    [InlineData(new[] { "--script-engine", "il" }, false, true, true, null)]
    [InlineData(new[] { "--script-engine", "jint", "page.html" }, false, true, false, "page.html")]
    [InlineData(new[] { "--in-process", "--no-sandbox", "--script-engine", "il", "https://example.test/" }, true, false, true, "https://example.test/")]
    // --out-of-process, the old option, is the default now (#1488) and no start address.
    [InlineData(new[] { "--out-of-process", "page.html" }, false, true, false, "page.html")]
    [InlineData(new[] { "page.html", "--script-engine", "il" }, false, true, true, "page.html")]
    [InlineData(new[] { "--script-engine", "v8", "page.html" }, false, true, false, "page.html")]
    [InlineData(new[] { "--script-engine" }, false, true, false, null)]
    public void The_script_engine_option_and_its_value_are_no_start_address(string[] args, bool inProcess, bool sandbox, bool ownScriptEngine,
        string? startUrl)
    {
        Assert.Equal((inProcess, sandbox, ownScriptEngine, startUrl), DemoEngine.ParseArguments(args));
    }
}
