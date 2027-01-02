namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>
/// The assertions of the suite that contradict WebAssembly 3.0, left out of the counts (#1599): the proposal folders keep
/// the rules from before their merge. Each is named with its reason in <c>tests/data/wasm-spec/README.md</c> and, from
/// <c>left-out.md</c> of the results folder, in report.md under "Left out".
/// </summary>
internal static class KnownDeviations
{
    private const string MultipleTables =
        "expect several tables in one module to be invalid, the rule before WebAssembly 3.0; core 3.0 allows them (reference types, `core/table.wast`)";

    public static readonly IReadOnlyList<(string File, int Line, string Reason)> All =
    [
        ("proposals/threads/imports.wast", 309, MultipleTables),
        ("proposals/threads/imports.wast", 313, MultipleTables),
        ("proposals/threads/imports.wast", 317, MultipleTables),
    ];

    /// <summary>Whether the assertion on a line of a suite file (relative to the suite folder) is left out.</summary>
    public static bool Covers(string file, int line) => All.Any(d => d.File == file && d.Line == line);

    /// <summary>The line of report.md's "Left out" section about the left-out assertions.</summary>
    public static string LeftOutLine() =>
        "Left out of the WebAssembly spec counts as known deviations from core 3.0 (#1599, see `tests/data/wasm-spec/README.md`): "
        + string.Join("; ", All.GroupBy(d => (d.File, d.Reason)).Select(g =>
            $"`{g.Key.File}` lines {string.Join(", ", g.Select(d => d.Line))}, which {g.Key.Reason}"))
        + ".\n";
}
