namespace ManagedWebEngine.Soak.Tests;

/// <summary>The report: the CSV files, the chart and report.md with the verdict, the growth table, crashes and hangs.</summary>
public sealed class ReportTests : IDisposable
{
    private const long Mb = 1024 * 1024;
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-soak-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly SoakOptions Options = SoakOptions.Default with { Tabs = 2, Duration = TimeSpan.FromMinutes(60) };

    private static SoakResult Result(KillCheck kill) => new(
        [
            new Sample(TimeSpan.FromSeconds(30), "tab-1", 10, 200 * Mb, 50 * Mb, 3, "local-spa"),
            new Sample(TimeSpan.FromSeconds(30), "network", 11, 80 * Mb),
        ],
        [new SoakEvent(TimeSpan.FromMinutes(12), "crash", 2, "heise", "Exited: the renderer | ended"), new SoakEvent(TimeSpan.FromMinutes(30), "kill", 1, "orf", "Exited")],
        kill, TimeSpan.FromMinutes(60));

    [Fact]
    public void The_report_names_the_suspects_the_crash_check_and_every_crash_with_time_and_site()
    {
        Growth[] growth = [new("tab-1", 10, 9, 200, 260, 60, 0.98, true), new("network", 11, 9, 80, 80, 0, 0, false)];

        Report.Write(_folder, Options, Result(new KillCheck(true, true, "renderer 10 killed")), growth);

        var md = File.ReadAllText(Path.Combine(_folder, "report.md"));
        Assert.Contains("1 leak suspect(s): tab-1 (60.0 MB/h).", md, StringComparison.Ordinal);
        Assert.Contains("Crash check: passed: renderer 10 killed.", md, StringComparison.Ordinal);
        Assert.Contains("| tab-1 | 10 | 9 | 200.0 | 260.0 | 60.0 | 0.98 | **yes** |", md, StringComparison.Ordinal);
        Assert.Contains("| 00:12:00 | crash | 2 | heise | Exited: the renderer \\| ended |", md, StringComparison.Ordinal);
        Assert.Contains("![Resident set per process](memory.svg)", md, StringComparison.Ordinal);

        Assert.Equal("elapsed_s,process,pid,rss_mb,managed_heap_mb,gen2_collections,site\n30,tab-1,10,200.0,50.0,3,local-spa\n30,network,11,80.0,,,\n",
            File.ReadAllText(Path.Combine(_folder, "samples.csv")));
        Assert.Contains("720,crash,2,heise,\"Exited: the renderer | ended\"", File.ReadAllText(Path.Combine(_folder, "events.csv")), StringComparison.Ordinal);
        var svg = File.ReadAllText(Path.Combine(_folder, "memory.svg"));
        Assert.StartsWith("<svg ", svg, StringComparison.Ordinal);
        Assert.Contains(">tab-1</text>", svg, StringComparison.Ordinal);
        Assert.Contains(">network</text>", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_suspects_the_verdict_says_so()
    {
        Report.Write(_folder, Options, Result(new KillCheck(false, false, "no kill asked (--no-kill)")), []);

        var md = File.ReadAllText(Path.Combine(_folder, "report.md"));
        Assert.Contains("No leak suspect", md, StringComparison.Ordinal);
        Assert.Contains("Crash check: not done: no kill asked (--no-kill).", md, StringComparison.Ordinal);
    }

    [Fact]
    public void The_verdict_file_says_passed_or_failed_with_the_reason_in_one_line()
    {
        Report.Write(_folder, Options, Result(new KillCheck(true, true, "renderer 10 killed")), []);
        var passed = File.ReadAllText(Path.Combine(_folder, "verdict.txt")).TrimEnd('\n').Split('\t');
        Assert.Equal("passed", passed[0]);
        Assert.Equal("no leak suspect, crash check passed (60 min, 1 crashes, 0 hangs, 0 processes rated)", passed[1]);

        Growth[] growth = [new("tab-1", 10, 9, 200, 260, 60, 0.98, true)];
        var failed = Report.Verdict(Result(new KillCheck(true, false, "page 2 crashed too")), growth).TrimEnd('\n').Split('\t');
        Assert.Equal("failed", failed[0]);
        Assert.Contains("1 leak suspect(s): tab-1 60.0 MB/h", failed[1], StringComparison.Ordinal);
        Assert.Contains("crash check failed: page 2 crashed too", failed[1], StringComparison.Ordinal);

        var stopped = new SoakResult([], [new SoakEvent(TimeSpan.FromMinutes(7), "stopped", 0, "-", "the run stopped: IOException: gone")],
            new KillCheck(false, false, "the run ended before the kill"), TimeSpan.FromMinutes(7));
        Assert.Equal("failed\tstopped after 7.0 min: the run stopped: IOException: gone (7 min, 0 crashes, 0 hangs, 0 processes rated)\n",
            Report.Verdict(stopped, []));
    }
}
