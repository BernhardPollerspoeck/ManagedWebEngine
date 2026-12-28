namespace ManagedWebEngine.Ipc;

/// <summary>
/// The media process of an engine (#1486), kept by the host: started from the media program (ManagedWebEngine.MediaProcess) on
/// the first use of a media element by any renderer, it serves every renderer of the engine with the system's media backend.
/// When it ended (a codec crash, or someone killed it) the renderers' connections break, their media elements report an
/// error, and the next connection a renderer asks for starts it again.
/// </summary>
/// <param name="programPath">The media program (its .dll or executable).</param>
/// <param name="allowedIdentity">The sandboxed renderers' identity, which may connect to its pipe too (Windows).</param>
/// <param name="fakeCaptureDevices">
/// The capture backend lists the test camera and the test microphone instead of the system's devices (#1505,
/// <c>--fake-capture-devices</c>).
/// </param>
public sealed class MediaProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null, bool fakeCaptureDevices = false)
    : HelperProcess("media", programPath, allowedIdentity, startTimeout)
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _grants = [];

    protected override IEnumerable<string> Arguments => fakeCaptureDevices ? ["--fake-capture-devices"] : [];

    /// <summary>
    /// The renderer with capture token <paramref name="token"/> may open the system's devices of <paramref name="kind"/> from
    /// now on (#1506: a page of it was allowed the camera or the microphone); kept for a restarted media process.
    /// </summary>
    public void GrantCapture(string token, Media.CaptureDeviceKind kind)
    {
        var line = $"grant {token} {(kind == Media.CaptureDeviceKind.VideoInput ? "video" : "audio")}";
        lock (_lock)
        {
            if (!_grants.Add(line))
            {
                return;
            }
        }

        WriteInput(line);
    }

    /// <summary>
    /// The renderer of <paramref name="token"/> may open the real screen or window <paramref name="sourceId"/> from now on
    /// (#1515: the person chose it for a page of it); kept for a restarted media process, taken back with the token's grants.
    /// </summary>
    public void GrantScreen(string token, string sourceId)
    {
        var line = $"grant {token} screen {sourceId}";
        lock (_lock)
        {
            if (!_grants.Add(line))
            {
                return;
            }
        }

        WriteInput(line);
    }

    /// <summary>
    /// Takes every grant of <paramref name="token"/> back (#1506): the renderer's page went to another document, or the host
    /// stopped its capture; the next allowed request grants again. Open devices stay open until their tracks stop.
    /// </summary>
    public void RevokeCapture(string token)
    {
        lock (_lock)
        {
            if (_grants.RemoveWhere(line => line.Split(' ')[1] == token) == 0)
            {
                return;
            }
        }

        WriteInput($"revoke {token}");
    }

    protected override void Started()
    {
        string[] grants;
        lock (_lock)
        {
            grants = [.. _grants];
        }

        foreach (var line in grants)
        {
            WriteInput(line);
        }
    }
}
