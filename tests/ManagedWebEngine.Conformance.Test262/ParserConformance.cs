using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The parse-only mode of the runner for the own parser (#1390): every test file is parsed with the goal its flags give
/// (module, onlyStrict, noStrict, raw; otherwise sloppy and strict). A positive test passes when it parses in every mode,
/// a test with <c>negative: phase: parse</c> when it is rejected with a SyntaxError in every mode. Tests that need a
/// syntax beyond ECMAScript 2025 (stage-3 proposals) are skipped.
/// </summary>
internal static class ParserConformance
{
    /// <summary>The features whose syntax is newer than ECMAScript 2025: out of the parser's scope.</summary>
    public static IReadOnlySet<string> SkippedFeatures { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "decorators", "explicit-resource-management", "import-defer", "source-phase-imports", "source-phase-imports-module-source",
    };

    public static TestOutcome Run(string source)
    {
        var frontmatter = Frontmatter.Parse(source);
        if (frontmatter.Features.FirstOrDefault(SkippedFeatures.Contains) is { } feature)
        {
            return new TestOutcome(TestResult.SkipFeature, $"syntax newer than ES2025: {feature}");
        }

        var negative = frontmatter.NegativePhase == "parse";
        if (frontmatter.Module)
        {
            return Judge(JavaScriptParser.ParseModule(source), negative, "module");
        }

        if (frontmatter.Raw || frontmatter.NoStrict)
        {
            return Judge(JavaScriptParser.ParseScript(source), negative, "sloppy");
        }

        if (frontmatter.OnlyStrict)
        {
            return Judge(JavaScriptParser.ParseScript(source, new ParserOptions { Strict = true }), negative, "strict");
        }

        var sloppy = Judge(JavaScriptParser.ParseScript(source), negative, "sloppy");
        return sloppy.Result != TestResult.Pass ? sloppy : Judge(JavaScriptParser.ParseScript(source, new ParserOptions { Strict = true }), negative, "strict");
    }

    private static TestOutcome Judge(ParseResult result, bool negative, string mode) => (result.Error, negative) switch
    {
        (null, false) or (not null, true) => new TestOutcome(TestResult.Pass, string.Empty),
        (null, true) => new TestOutcome(TestResult.Fail, $"{mode}: parsed, expected a SyntaxError"),
        ({ } error, false) => new TestOutcome(TestResult.Fail, $"{mode}: {error.Message} ({error.Position.Line}:{error.Position.Column})"),
    };
}
