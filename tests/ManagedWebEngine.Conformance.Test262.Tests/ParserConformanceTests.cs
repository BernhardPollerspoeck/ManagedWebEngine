namespace ManagedWebEngine.Conformance.Test262.Tests;

public sealed class ParserConformanceTests
{
    private static string Test(string metadata, string body) => $"/*---\n{metadata}\n---*/\n{body}\n";

    [Fact]
    public void A_positive_test_passes_when_it_parses_in_sloppy_and_strict_mode()
    {
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("description: ok", "var x = 1;")).Result);

        // Parses sloppy, but not strict: without flags both modes run.
        var outcome = ParserConformance.Run(Test("description: with", "with (o) {}"));
        Assert.Equal(TestResult.Fail, outcome.Result);
        Assert.StartsWith("strict:", outcome.Note, StringComparison.Ordinal);
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("flags: [noStrict]", "with (o) {}")).Result);
    }

    [Fact]
    public void A_parse_negative_test_passes_when_it_is_rejected()
    {
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("negative:\n  phase: parse\n  type: SyntaxError", "var 1;")).Result);
        var outcome = ParserConformance.Run(Test("negative:\n  phase: parse\n  type: SyntaxError", "var a;"));
        Assert.Equal(TestResult.Fail, outcome.Result);
        Assert.Equal("sloppy: parsed, expected a SyntaxError", outcome.Note);

        // A runtime-negative test only has to parse.
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("negative:\n  phase: runtime\n  type: Test262Error", "throw 1;")).Result);
    }

    [Fact]
    public void Flags_choose_the_goal_and_newer_syntax_parses()
    {
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("flags: [module]", "export const a = await 1;")).Result);
        Assert.Equal(TestResult.Fail, ParserConformance.Run(Test("flags: [onlyStrict]", "var let;")).Result);
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("flags: [raw]", "var let;")).Result);

        // Import defer and the source phase imports parse since #1586, in modules only.
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("features: [import-defer]\nflags: [module]", "import defer * as ns from './x.js';")).Result);
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("features: [source-phase-imports]\nflags: [module]", "import source s from './x.js';")).Result);
        Assert.Equal(TestResult.Fail, ParserConformance.Run(Test("features: [import-defer]", "import defer * as ns from './x.js';")).Result);

        // Decorators and explicit resource management parse since #1470.
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("features: [decorators]", "@dec class A {}")).Result);
        Assert.Equal(TestResult.Pass, ParserConformance.Run(Test("features: [explicit-resource-management]", "{ using a = null; }")).Result);
    }
}
