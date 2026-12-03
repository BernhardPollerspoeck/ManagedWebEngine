namespace ManagedWebEngine.Core;

/// <summary>
/// How long the phases of a page's current navigation took, summed over every rendering update since the navigation
/// started: HTML parse, style (cascade and computed values), layout, paint phase (fragments to display list) and raster
/// (paint backend and reading the pixels). <see cref="Total"/> is the wall time from the start of the navigation to the end of
/// the latest frame, so it includes loading and waiting and is at least the sum of the phases.
/// </summary>
public sealed record RenderTimings(TimeSpan Parse, TimeSpan Style, TimeSpan Layout, TimeSpan Paint, TimeSpan Raster, TimeSpan Total)
{
    /// <summary>
    /// How many frames of the navigation were composited from the last display list with new layer properties, without the
    /// paint phase (#1201): transform and opacity animations of elements in layers of their own.
    /// </summary>
    public int CompositedFrames { get; init; }
}
