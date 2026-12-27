using ManagedWebEngine.Media;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The kinds of capture devices the host allowed per renderer (#1506), in the media process: the host grants a renderer's
/// capture token a kind after the person allowed a page of it the camera or the microphone, and the media server opens the
/// system's devices of that kind only for connections with that token. The grants live as long as the media process; the
/// host sends them again to a new one. Thread-safe.
/// </summary>
public sealed class CaptureGrants
{
    private readonly Lock _lock = new();
    private readonly HashSet<(string Token, CaptureDeviceKind Kind)> _granted = [];

    public void Grant(string token, CaptureDeviceKind kind)
    {
        lock (_lock)
        {
            _granted.Add((token, kind));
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
    /// One line of the host's standard input: <c>grant &lt;token&gt; video|audio</c>; false for anything else, which changes
    /// nothing.
    /// </summary>
    public bool Apply(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not ["grant", { Length: > 0 } token, var kind] || kind is not ("video" or "audio"))
        {
            return false;
        }

        Grant(token, kind == "video" ? CaptureDeviceKind.VideoInput : CaptureDeviceKind.AudioInput);
        return true;
    }
}
