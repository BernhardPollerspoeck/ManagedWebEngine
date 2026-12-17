namespace ManagedWebEngine.RealSites;

/// <summary>
/// The limits of a run: the timeout per site and browser (navigation to the load event) and the settle time after the load
/// event, before the screenshots, and whether each site runs once more in the engine with the Firefox mask for its site
/// (<c>--firefox-mask</c>, the bot-check investigation of #1389). Viewport and full-page cap are fixed, so every run is comparable.
/// <paramref name="CacheFolder"/> (<c>--cache</c>, #1431): the engine keeps its HTTP cache on disk there, as the demo window
/// does, across the sites and across runs; null keeps a fresh in-memory cache per site.
/// </summary>
internal sealed record RunOptions(TimeSpan SiteTimeout, TimeSpan Settle, bool FirefoxMask = false, string? CacheFolder = null)
{
    public const int Width = 1280;

    public const int Height = 800;

    /// <summary>The tallest full-page screenshot in px.</summary>
    public const int MaxFullPageHeight = 10_000;

    public static RunOptions Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));
}
