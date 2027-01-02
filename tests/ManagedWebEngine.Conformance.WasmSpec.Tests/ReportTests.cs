namespace ManagedWebEngine.Conformance.WasmSpec.Tests;

public sealed class ReportTests
{
    [Fact]
    public void The_report_line_and_the_change_against_the_baseline()
    {
        Assert.Equal("WebAssembly spec: 3 of 4 assertions passed (75.0 %)", Report.Line(3, 4));
        Assert.Equal(3, Report.ParseBaseline("3 of 4\n"));
        Assert.Null(Report.ParseBaseline("none"));
        Assert.Equal("+2 against the baseline (1 passed)", Report.Change(3, 1, string.Empty));
        Assert.Equal("-1 against the baseline (4 passed)", Report.Change(3, 4, string.Empty));
        Assert.Equal("no change against the baseline (3 passed)", Report.Change(3, 3, string.Empty));
        Assert.Equal("no baseline", Report.Change(3, null, string.Empty));
    }

    [Theory]
    [InlineData("core/i32.wast", "core")]
    [InlineData("core/simd_lane.wast", "simd")]
    [InlineData("core/try_table.wast", "exceptions")]
    [InlineData("legacy/try_delegate.wast", "legacy")]
    [InlineData("proposals/threads/atomic.wast", "threads")]
    [InlineData("core/array_copy.wast", "gc")]
    [InlineData("core/struct.wast", "gc")]
    [InlineData("core/return_call_ref.wast", "tail-call")]
    public void A_file_belongs_to_a_feature(string file, string feature) => Assert.Equal(feature, Features.Of(file));

    [Fact]
    public void The_feature_table_has_every_feature_in_order_and_a_total()
    {
        FileResult[] files =
        [
            new("core/i32.wast", "core", 9, 10, 0, string.Empty),
            new("core/simd_lane.wast", "simd", 0, 5, 0, "line 1: ..."),
        ];

        var table = Report.FeatureTable(files).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("| core | 1 | 9 | 1 | 10 | 90.0 |", table[2]);
        Assert.Equal("| simd | 1 | 0 | 5 | 5 | 0.0 |", table[3]);
        Assert.Equal("| exceptions | 0 | 0 | 0 | 0 | - |", table[4]);
        Assert.Equal(["core", "simd", "exceptions", "legacy", "threads", "gc", "tail-call", "**all**"], table.Skip(2).Select(row => row.Split(" | ")[0][2..]));
        Assert.Equal("| **all** | 2 | 9 | 6 | 15 | 60.0 |", table[^1]);
        Assert.Equal("file\tfeature\tpassed\ttotal\tnote\ncore/simd_lane.wast\tsimd\t0\t5\tline 1: ...\n", Report.ResultsTsv(files[1..]));
    }

    [Fact]
    public void Each_assertion_is_a_test_of_the_baseline_and_fails_when_it_failed_once()
    {
        var file = new FileResult("core/i32.wast", "core", 1, 3, 0, string.Empty)
        {
            Assertions = [new AssertionResult(10, "assert_return", true, null), new AssertionResult(12, "assert_trap", false, "no trap"),
                new AssertionResult(12, "assert_trap", true, null)],
        };

        Assert.Equal(new Dictionary<string, string> { ["core/i32.wast\t10"] = "pass", ["core/i32.wast\t12"] = "fail" }, Report.PerAssertion([file]));
    }

    [Fact]
    public void The_threads_assertions_that_contradict_core_3_0_are_left_out_and_named()
    {
        Assert.True(KnownDeviations.Covers("proposals/threads/imports.wast", 309));
        Assert.True(KnownDeviations.Covers("proposals/threads/imports.wast", 317));
        Assert.False(KnownDeviations.Covers("proposals/threads/imports.wast", 305));
        Assert.False(KnownDeviations.Covers("core/imports.wast", 309));
        Assert.Contains("`proposals/threads/imports.wast` lines 309, 313, 317", KnownDeviations.LeftOutLine());
    }
}
