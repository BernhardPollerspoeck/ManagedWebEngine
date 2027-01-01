using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Perfolizer.Horology;

// Runs the suite with a short job in this process (no generated projects, so it runs with the repo's SDK as is) and
// exports GitHub Markdown reports. Arguments go to BenchmarkDotNet, e.g. --filter "*Layout*" --artifacts <folder>.
var job = Job.ShortRun
    .WithToolchain(InProcessEmitToolchain.Instance)
    .WithIterationTime(TimeInterval.FromMilliseconds(100))
    .WithId("Short");
var config = DefaultConfig.Instance
    .AddJob(job)
    .AddExporter(MarkdownExporter.GitHub)
    .WithSummaryStyle(SummaryStyle.Default.WithMaxParameterColumnWidth(40))
    .WithOptions(ConfigOptions.JoinSummary);
if (args is ["--style-gc-trace"])
{
    // The GC events of the style phase with and without a laid-out document (#1613), no benchmark.
    ManagedWebEngine.Benchmarks.StyleGcTrace.Run();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(ManagedWebEngine.Benchmarks.PipelineBenchmarks).Assembly).Run(args, config);
