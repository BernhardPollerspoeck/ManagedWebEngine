namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>The demo's command line (DemoEngine.ParseArguments): the engine options and the start address.</summary>
public sealed class DemoArgumentsTests
{
    [Theory]
    // The own engine Script.IL is the default since #1498; --script-engine jint runs the pages on Jint.
    [InlineData(new string[0], false, true, true, false, null)]
    [InlineData(new[] { "--script-engine", "il" }, false, true, true, false, null)]
    [InlineData(new[] { "--script-engine", "jint", "page.html" }, false, true, false, false, "page.html")]
    [InlineData(new[] { "--in-process", "--no-sandbox", "--script-engine", "jint", "https://example.test/" }, true, false, false, false, "https://example.test/")]
    // --out-of-process, the old option, is the default now (#1488) and no start address.
    [InlineData(new[] { "--out-of-process", "page.html" }, false, true, true, false, "page.html")]
    [InlineData(new[] { "page.html", "--script-engine", "jint" }, false, true, false, false, "page.html")]
    [InlineData(new[] { "--script-engine", "v8", "page.html" }, false, true, true, false, "page.html")]
    [InlineData(new[] { "--script-engine" }, false, true, true, false, null)]
    [InlineData(new[] { "--fake-capture-devices", "page.html" }, false, true, true, true, "page.html")]
    [InlineData(new[] { "--out-of-process", "--fake-capture-devices" }, false, true, true, true, null)]
    public void The_engine_options_and_their_values_are_no_start_address(string[] args, bool inProcess, bool sandbox, bool ownScriptEngine,
        bool fakeCaptureDevices, string? startUrl)
    {
        Assert.Equal((inProcess, sandbox, ownScriptEngine, fakeCaptureDevices, startUrl), DemoEngine.ParseArguments(args));
    }
}
