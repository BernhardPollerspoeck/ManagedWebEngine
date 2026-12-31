namespace ManagedWebEngine.RealSites;

/// <summary>
/// The limits of a run: the timeout per site and browser (navigation to the load event) and the settle time after the load
/// event, before the screenshots, and whether each site runs once more in the engine with the Firefox mask for its site
/// (<c>--firefox-mask</c>, the bot-check investigation of #1389). Viewport and full-page cap are fixed, so every run is comparable.
/// <paramref name="CacheFolder"/> (<c>--cache</c>, #1431): the engine keeps its HTTP cache on disk there, as the demo window
/// does, across the sites and across runs; null keeps a fresh in-memory cache per site.
/// <paramref name="OutOfProcess"/> (<c>--out-of-process</c>, #1463): the engine runs in its renderer and network processes,
/// the renderer sandboxed as in the hosts (on Linux: namespaces where allowed, the seccomp filter and Landlock); the cache
/// counts are not available then.
/// <paramref name="LayoutMetrics"/> (<c>--layout-metrics</c>, #1477): the summary gets the section "Style and layout" with the
/// engine's style and layout figures per site (<see cref="LayoutFigures"/>).
/// <paramref name="OwnScriptEngine"/> (<c>--engine il</c>, #1583): the engine runs the pages on the own JavaScript engine
/// (Script.IL) instead of Jint, the default (<c>--engine jint</c>), as the WPT and test262 runners do.
/// </summary>
internal sealed record RunOptions(TimeSpan SiteTimeout, TimeSpan Settle, bool FirefoxMask = false, string? CacheFolder = null,
    bool OutOfProcess = false, bool LayoutMetrics = false, bool OwnScriptEngine = false)
{
    public const int Width = 1280;

    public const int Height = 800;

    /// <summary>The tallest full-page screenshot in px.</summary>
    public const int MaxFullPageHeight = 10_000;

    public static RunOptions Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));

    /// <summary>The name of the script engine in the reports: "Jint" or "Script.IL".</summary>
    public string ScriptEngineLabel => OwnScriptEngine ? "Script.IL" : "Jint";

    /// <summary>The value of <c>--engine</c> as the worker's argument: "jint" or "il".</summary>
    public string ScriptEngineArgument => OwnScriptEngine ? "il" : "jint";

    /// <summary>
    /// The value of <c>--engine</c> (#1583): true for "il" (Script.IL), false for "jint"; null for anything else, a usage error.
    /// </summary>
    public static bool? ParseEngine(string name) => name switch
    {
        "jint" => false,
        "il" => true,
        _ => null,
    };
}
