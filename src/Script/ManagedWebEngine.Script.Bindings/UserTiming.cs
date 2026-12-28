using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The times of performance.measure() (User Timing 3, 3.1.3, #1475): a start or end is a mark's name (its latest mark) or a
/// time in ms; with an options dictionary, start, end and duration combine, but not all three.
/// </summary>
public static class UserTiming
{
    /// <summary>A start or end of a measure: a mark's name or a time; null when absent.</summary>
    public readonly record struct Endpoint(string? Mark, double Time);

    /// <summary>The start and end of a measure; <paramref name="markTime"/> gives the latest mark of a name, null for none.</summary>
    public static (double Start, double End) Measure(bool options, Endpoint? start, Endpoint? end, double? duration, double now,
        Func<string, double?> markTime)
    {
        if (options && start is not null && end is not null && duration is not null)
        {
            throw BindingError.Type("Failed to execute 'measure' on 'Performance': If a non-empty PerformanceMeasureOptions object was passed, it must not have all of its 'start', 'duration', and 'end' properties.");
        }

        double TimeOf(Endpoint endpoint) => endpoint.Mark is { } name
            ? markTime(name) ?? throw new DomException("SyntaxError", $"Failed to execute 'measure' on 'Performance': The mark '{name}' does not exist.")
            : endpoint.Time;

        var endTime = end is { } e ? TimeOf(e) : start is { } s0 && duration is { } d0 ? TimeOf(s0) + d0 : now;
        var startTime = start is { } s ? TimeOf(s) : duration is { } d ? endTime - d : 0;
        return (startTime, endTime);
    }
}
