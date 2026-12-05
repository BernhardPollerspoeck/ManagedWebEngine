namespace ManagedWebEngine.RealSites;

/// <summary>
/// The limits of a run: the timeout per site and browser (navigation to the load event) and the settle time after the load
/// event, before the screenshots. Viewport and full-page cap are fixed, so every run is comparable.
/// </summary>
internal sealed record RunOptions(TimeSpan SiteTimeout, TimeSpan Settle)
{
    public const int Width = 1280;

    public const int Height = 800;

    /// <summary>The tallest full-page screenshot in px.</summary>
    public const int MaxFullPageHeight = 10_000;

    public static RunOptions Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));
}
