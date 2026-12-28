using ManagedWebEngine.Media;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The kinds of capture devices the host allowed per renderer (#1506), in the media process: the host grants a renderer's
/// capture token a kind after the person allowed a page of it the camera or the microphone, and the media server opens the
/// system's devices of that kind only for connections with that token. The host takes them back when the renderer's page
/// commits a navigation or the host stops its capture; it sends the rest again to a new media process. Thread-safe.
/// </summary>
public sealed class CaptureGrants
{
    private readonly Lock _lock = new();
    private readonly HashSet<(string Token, CaptureDeviceKind Kind)> _granted = [];
    private readonly HashSet<(string Token, string Source)> _screens = [];

    /// <summary>The renderer of <paramref name="token"/> may open the real screen <paramref name="sourceId"/> (#1515).</summary>
    public void GrantScreen(string token, string sourceId)
    {
        lock (_lock)
        {
            _screens.Add((token, sourceId));
        }
    }

    /// <summary>Whether the renderer of <paramref name="token"/> may open the real screen <paramref name="sourceId"/>.</summary>
    public bool IsScreenGranted(string token, string sourceId)
    {
        lock (_lock)
        {
            return _screens.Contains((token, sourceId));
        }
    }

    public void Grant(string token, CaptureDeviceKind kind)
    {
        lock (_lock)
        {
            _granted.Add((token, kind));
        }
    }

    /// <summary>Takes every grant of <paramref name="token"/> back (the renderer's page went elsewhere, or the host stopped it).</summary>
    public void Revoke(string token)
    {
        lock (_lock)
        {
            _granted.RemoveWhere(grant => grant.Token == token);
            _screens.RemoveWhere(grant => grant.Token == token);
        }
    }

    public bool IsGranted(string token, CaptureDeviceKind kind)
    {
        lock (_lock)
        {
            return _granted.Contains((token, kind));
        }
    }

    /// <summary>
    /// One line of the host's standard input: <c>grant &lt;token&gt; video|audio</c> or <c>revoke &lt;token&gt;</c>; false for
    /// anything else, which changes nothing.
    /// </summary>
    public bool Apply(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["revoke", { Length: > 0 } revoked])
        {
            Revoke(revoked);
            return true;
        }

        if (parts is ["grant", { Length: > 0 } screenToken, "screen", { Length: > 0 } source])
        {
            GrantScreen(screenToken, source);
            return true;
        }

        if (parts is not ["grant", { Length: > 0 } token, var kind] || kind is not ("video" or "audio"))
        {
            return false;
        }

        Grant(token, kind == "video" ? CaptureDeviceKind.VideoInput : CaptureDeviceKind.AudioInput);
        return true;
    }
}
