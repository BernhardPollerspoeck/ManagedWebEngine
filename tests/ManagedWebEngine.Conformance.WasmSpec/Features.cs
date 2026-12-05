namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>
/// The feature of a suite file, for the counts per feature: the suite's <c>core/</c> folder holds every merged proposal in
/// one flat folder, so the feature comes from the file name; <c>proposals/threads/</c> is threads, <c>legacy/</c> the legacy
/// exception handling (try, catch, catch_all, delegate, rethrow).
/// </summary>
internal static class Features
{
    /// <summary>The features in the order of the report.</summary>
    public static readonly string[] All = ["core", "simd", "exceptions", "legacy", "threads", "gc", "tail-call"];

    private static readonly HashSet<string> Exceptions = new(StringComparer.Ordinal) { "tag", "throw", "throw_ref", "try_table", "cast" };

    // GC and the typed function references it builds on (call_ref, br_on_null, ref_as_non_null, non-defaultable locals).
    private static readonly HashSet<string> Gc = new(StringComparer.Ordinal)
    {
        "binary-gc", "br_on_cast", "br_on_cast_fail", "extern", "i31", "ref_cast", "ref_eq", "ref_test", "struct",
        "type-canon", "type-equivalence", "type-rec", "type-subtyping",
        "call_ref", "br_on_null", "br_on_non_null", "ref_as_non_null", "local_init",
    };

    /// <summary>The feature of a file by its path relative to the suite folder (e.g. <c>core/simd_lane.wast</c>).</summary>
    public static string Of(string relativePath)
    {
        var path = relativePath.Replace('\\', '/');
        if (path.StartsWith("proposals/threads/", StringComparison.Ordinal))
        {
            return "threads";
        }

        if (path.StartsWith("legacy/", StringComparison.Ordinal))
        {
            return "legacy";
        }

        var name = Path.GetFileNameWithoutExtension(path);
        return name switch
        {
            _ when name.StartsWith("simd_", StringComparison.Ordinal) => "simd",
            _ when name.StartsWith("return_call", StringComparison.Ordinal) => "tail-call",
            _ when name.StartsWith("array", StringComparison.Ordinal) || Gc.Contains(name) => "gc",
            _ when Exceptions.Contains(name) => "exceptions",
            _ => "core",
        };
    }
}
