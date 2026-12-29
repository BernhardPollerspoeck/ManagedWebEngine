using ManagedWebEngine.Media;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The kinds of capture devices the host allowed per renderer (#1506), in the media process: the host grants a renderer's
/// capture token a kind after the person allowed a page of it the camera or the microphone, and the media server opens the
/// system's devices of that kind only for connections with that token. The host takes them back when the renderer's page
/// commits a navigation or the host stops its capture; it sends the rest again to a new media process. A screen or window
/// the person chose for getDisplayMedia (#1515), and a portal's PipeWire remote the host handed over, is granted for one open
/// only, as the person is asked every time. Thread-safe.
/// </summary>
public sealed class CaptureGrants
{
    private readonly Lock _lock = new();
    private readonly HashSet<(string Token, CaptureDeviceKind Kind)> _granted = [];
    // The chosen X11 screens and windows (#1515), by token and source id, until the renderer opens them.
    private readonly HashSet<(string Token, string Source)> _screens = [];
    // The renderers allowed the system's sound with a screen (#1516), until they open it.
    private readonly HashSet<string> _systemAudio = [];
    // The portal's PipeWire remotes the host handed over (#1515), by token and node, until the renderer opens them.
    private readonly Dictionary<(string Token, uint Node), int> _remotes = [];

    /// <summary>
    /// The host hands over the PipeWire remote <paramref name="descriptor"/> of node <paramref name="node"/> for the renderer of
    /// <paramref name="token"/> (#1515), which may open it once (<see cref="TakeRemote"/>); kept by this process until then.
    /// </summary>
    public void GrantRemote(string token, uint node, int descriptor)
    {
        int previous;
        lock (_lock)
        {
            previous = _remotes.Remove((token, node), out var old) ? old : -1;
            _remotes[(token, node)] = descriptor;
        }

        if (previous >= 0)
        {
            DescriptorPassing.Close(previous);
        }
    }

    /// <summary>The remote handed over for <paramref name="token"/> and <paramref name="node"/>, now the caller's to close; -1 for none.</summary>
    public int TakeRemote(string token, uint node)
    {
        lock (_lock)
        {
            return _remotes.Remove((token, node), out var descriptor) ? descriptor : -1;
        }
    }

    /// <summary>The renderer of <paramref name="token"/> may open the real screen <paramref name="sourceId"/> once (#1515).</summary>
    public void GrantScreen(string token, string sourceId)
    {
        lock (_lock)
        {
            _screens.Add((token, sourceId));
        }
    }

    /// <summary>Whether the renderer of <paramref name="token"/> may open the real screen <paramref name="sourceId"/>; the grant is used up.</summary>
    public bool TakeScreen(string token, string sourceId)
    {
        lock (_lock)
        {
            return _screens.Remove((token, sourceId));
        }
    }

    /// <summary>The renderer of <paramref name="token"/> may open the system's sound once (#1516: allowed with a screen share).</summary>
    public void GrantSystemAudio(string token)
    {
        lock (_lock)
        {
            _systemAudio.Add(token);
        }
    }

    /// <summary>Whether the renderer of <paramref name="token"/> may open the system's sound; the grant is used up.</summary>
    public bool TakeSystemAudio(string token)
    {
        lock (_lock)
        {
            return _systemAudio.Remove(token);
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
        }

        RevokeScreens(token);
    }

    /// <summary>
    /// Takes the unused screens, PipeWire remotes and system sound (#1516) of <paramref name="token"/> back (#1515: the host
    /// ended its screen sharing).
    /// </summary>
    public void RevokeScreens(string token)
    {
        lock (_lock)
        {
            _screens.RemoveWhere(grant => grant.Token == token);
            _systemAudio.Remove(token);
            foreach (var key in _remotes.Keys.Where(key => key.Token == token).ToList())
            {
                _remotes.Remove(key, out var descriptor);
                DescriptorPassing.Close(descriptor);
            }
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
    /// One line of the host's standard input: <c>grant &lt;token&gt; video|audio</c>, <c>revoke &lt;token&gt;</c> or
    /// <c>revoke-screens &lt;token&gt;</c>; false for anything else, which changes nothing. Screens are granted over a
    /// connection of the host's own (<see cref="MediaMessageKind.GrantScreen"/>), which it waits for.
    /// </summary>
    public bool Apply(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["revoke", { Length: > 0 } revoked])
        {
            Revoke(revoked);
            return true;
        }

        if (parts is ["revoke-screens", { Length: > 0 } screensOf])
        {
            RevokeScreens(screensOf);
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
