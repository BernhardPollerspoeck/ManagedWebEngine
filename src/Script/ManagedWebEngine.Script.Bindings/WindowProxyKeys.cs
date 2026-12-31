namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The properties of another window of the page that both engines' window forwarders answer from the restricted window
/// (#1325, #1582): what a cross-origin window still answers (HTML CrossOriginProperties, as Chrome lists them), and what a
/// same-origin window keeps taking from it.
/// </summary>
public static class WindowProxyKeys
{
    /// <summary>What a cross-origin window answers without a SecurityError.</summary>
    public static IReadOnlyList<string> CrossOrigin { get; } =
        ["window", "self", "location", "close", "closed", "focus", "blur", "frames", "length", "top", "opener", "parent", "postMessage"];

    /// <summary>
    /// What a same-origin window still takes from the restricted window: the windows (so each stays one object in the caller's
    /// realm) and postMessage, which must send as the caller (its origin and event.source), not as the frame itself.
    /// </summary>
    public static IReadOnlyList<string> FromRestricted { get; } = ["window", "self", "frames", "top", "opener", "parent", "postMessage"];
}
