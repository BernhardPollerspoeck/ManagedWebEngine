namespace ManagedWebEngine.RealSites.Tests;

/// <summary>The script engine option of the real-site check, the acceptance check and the bot checks (#1583).</summary>
public class RunOptionsTests
{
    [Fact]
    public void The_default_runs_jint()
    {
        Assert.False(RunOptions.Default.OwnScriptEngine);
        Assert.Equal("jint", RunOptions.Default.ScriptEngineArgument);
        Assert.Equal("Jint", RunOptions.Default.ScriptEngineLabel);
    }

    [Theory]
    [InlineData("jint", false)]
    [InlineData("il", true)]
    public void Engine_takes_jint_or_il(string name, bool ownScriptEngine)
    {
        Assert.Equal(ownScriptEngine, RunOptions.ParseEngine(name));
        Assert.Equal(name, (RunOptions.Default with { OwnScriptEngine = ownScriptEngine }).ScriptEngineArgument);
    }

    [Theory]
    [InlineData("IL")]
    [InlineData("v8")]
    [InlineData("")]
    public void Any_other_engine_is_a_usage_error(string name) => Assert.Null(RunOptions.ParseEngine(name));

    [Fact]
    public void The_reports_of_the_own_engine_have_headings_of_their_own()
    {
        var il = RunOptions.Default with { OwnScriptEngine = true };

        var summary = Summary.Build([], "140.0", null, il, "2026-12-30", TimeSpan.FromMinutes(1));
        var acceptance = Acceptance.Report([], "140.0", null, il, "2026-12-30", TimeSpan.FromMinutes(1));

        Assert.StartsWith("## Real sites (Script.IL)\n\n", summary, StringComparison.Ordinal);
        Assert.StartsWith("# Acceptance check of real sites (Script.IL)\n\n", acceptance, StringComparison.Ordinal);
        Assert.StartsWith("## Real sites\n\n", Summary.Build([], "140.0", null, RunOptions.Default, "2026-12-30", TimeSpan.FromMinutes(1)),
            StringComparison.Ordinal);
    }
}
