using ManagedWebEngine.Conformance.History;

namespace ManagedWebEngine.Conformance.History.Tests;

/// <summary>Builds histories in memory: one point a day from 2026-01-01 on.</summary>
internal static class FakeHistory
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static List<HistoryPoint> Points(string suite, int count, int total = 1000) =>
        Enumerable.Range(0, count)
            .Select(i => new HistoryPoint(Start.AddDays(i), $"{i:x8}aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", suite, new Baseline(100 + i * 20, total)))
            .ToList();
}
