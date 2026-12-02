namespace ManagedWebEngine.Conformance.History;

/// <summary>One commit that changed a suite's <c>baseline.txt</c>, with the baseline as it was in that commit.</summary>
internal sealed record HistoryPoint(DateTimeOffset Date, string Commit, string Suite, Baseline Baseline)
{
    /// <summary>The passed share in percent, or null when the baseline of that commit has no total.</summary>
    public double? Percent => Baseline.Total is { } total ? 100.0 * Baseline.Passed / total : null;
}
