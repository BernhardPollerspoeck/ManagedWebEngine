namespace ManagedWebEngine.Soak.Tests;

/// <summary>The script engine option of the soak run (#1583): Jint by default, Script.IL with <c>--engine il</c>.</summary>
public sealed class SoakOptionsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-soak-options-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_default_renderers_run_jint()
    {
        Assert.False(SoakOptions.Default.OwnScriptEngine);
        Assert.False(SoakRun.RendererOptions(SoakOptions.Default).OwnScriptEngine);
        Assert.Equal("Jint", SoakOptions.Default.ScriptEngineLabel);
    }

    [Fact]
    public void Engine_il_runs_the_renderers_on_the_own_engine()
    {
        var options = SoakOptions.Default with { OwnScriptEngine = SoakOptions.ParseEngine("il") };

        Assert.True(SoakRun.RendererOptions(options).OwnScriptEngine);
        Assert.False(SoakOptions.ParseEngine("jint"));
        Assert.Throws<ArgumentException>(() => SoakOptions.ParseEngine("v8"));
    }

    [Fact]
    public void The_report_of_the_own_engine_has_a_heading_of_its_own()
    {
        var options = SoakOptions.Default with { Tabs = 2, Duration = TimeSpan.FromMinutes(1), OwnScriptEngine = true };

        Report.Write(_folder, options, new SoakResult([], [], new KillCheck(false, false, "no kill asked (--no-kill)"), TimeSpan.FromMinutes(1)), []);

        var md = File.ReadAllText(Path.Combine(_folder, "report.md"));
        Assert.StartsWith("# Soak run (Script.IL)\n\n2 pages out of process on Script.IL, ", md, StringComparison.Ordinal);
    }
}
