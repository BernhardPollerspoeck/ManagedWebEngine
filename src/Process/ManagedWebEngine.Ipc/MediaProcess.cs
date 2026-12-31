using ManagedWebEngine.Sandbox.Linux;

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
    // The tokens that were granted a screen or handed a PipeWire remote (#1515), so a revoke reaches the program.
    private readonly HashSet<string> _screenTokens = [];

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
    /// The renderer of <paramref name="token"/> may open the real screen or window <paramref name="sourceId"/> once (#1515: the
    /// person chose it for a page of it, and is asked again the next time). Starts the media program when it does not run yet
    /// and returns once it took the grant, over a connection of its own (<see cref="MediaMessageKind.GrantScreen"/>), so the
    /// renderer's open that follows finds it; not sent again to a restarted media process.
    /// </summary>
    public async Task GrantScreenAsync(string token, string sourceId, CancellationToken cancellationToken)
    {
        var endpoint = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            _screenTokens.Add(token);
        }

        await GrantScreenAsync(endpoint, token, sourceId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Hands the portal's PipeWire remote <paramref name="descriptor"/> (a descriptor of this process, which stays the caller's)
    /// of node <paramref name="node"/> to the media program for the renderer of <paramref name="token"/> (#1515, Linux), as
    /// <see cref="GrantScreenAsync(string, string, CancellationToken)"/> does with a screen's id, the descriptor (SCM_RIGHTS)
    /// after the message. The renderer opens it once with a <c>PipeWireScreenSource</c> without a descriptor; a revoke of the
    /// token closes it.
    /// </summary>
    public async Task GrantScreenRemoteAsync(string token, uint node, int descriptor, CancellationToken cancellationToken)
    {
        var endpoint = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            _screenTokens.Add(token);
        }

        await GrantScreenRemoteAsync(endpoint, token, node, descriptor, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The renderer of <paramref name="token"/> may open the system's sound once (#1516: the person allowed it with the screen
    /// share), granted as <see cref="GrantScreenAsync(string, string, CancellationToken)"/> grants a screen.
    /// </summary>
    public async Task GrantSystemAudioAsync(string token, CancellationToken cancellationToken)
    {
        var endpoint = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            _screenTokens.Add(token);
        }

        await GrantSystemAudioAsync(endpoint, token, cancellationToken).ConfigureAwait(false);
    }

    internal static Task GrantSystemAudioAsync(string endpoint, string token, CancellationToken cancellationToken) =>
        SendGrantAsync(endpoint, w =>
        {
            w.Write(token);
            w.Write((byte)ScreenSourceKind.SystemAudio);
        }, -1, cancellationToken);

    // The grants themselves, to the media server at endpoint (Linux): an X11 screen's id, or a PipeWire remote.
    internal static Task GrantScreenAsync(string endpoint, string token, string sourceId, CancellationToken cancellationToken) =>
        SendGrantAsync(endpoint, w =>
        {
            w.Write(token);
            w.Write((byte)ScreenSourceKind.X11);
            w.Write(sourceId);
        }, -1, cancellationToken);

    internal static Task GrantScreenRemoteAsync(string endpoint, string token, uint node, int descriptor, CancellationToken cancellationToken) =>
        SendGrantAsync(endpoint, w =>
        {
            w.Write(token);
            w.Write((byte)ScreenSourceKind.PipeWire);
            w.Write(node);
        }, descriptor, cancellationToken);

    private static async Task SendGrantAsync(string endpoint, Action<BinaryWriter> payload, int descriptor, CancellationToken cancellationToken)
    {
        using var connection = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream,
            System.Net.Sockets.ProtocolType.Unspecified);
        await connection.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(endpoint), cancellationToken).ConfigureAwait(false);
        connection.Send(MediaWire.Message(MediaMessageKind.GrantScreen, 0, payload));
        if (descriptor >= 0)
        {
            DescriptorPassing.Send(connection, descriptor);
        }

        // The program's reply (or its end): only then may the renderer open it.
        var reply = new byte[64];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await connection.ReceiveAsync(reply, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes every grant of <paramref name="token"/> back (#1506): the renderer's page went to another document, or the host
    /// stopped its capture; the next allowed request grants again. Open devices stay open until their tracks stop.
    /// </summary>
    public void RevokeCapture(string token)
    {
        lock (_lock)
        {
            if (_grants.RemoveWhere(line => line.Split(' ')[1] == token) == 0 && !_screenTokens.Remove(token))
            {
                return;
            }

            _screenTokens.Remove(token);
        }

        WriteInput($"revoke {token}");
    }

    /// <summary>
    /// Takes the unused screens and PipeWire remotes of <paramref name="token"/> back (#1515: the host ended the screen
    /// sharing only); the camera and microphone grants stay.
    /// </summary>
    public void RevokeScreens(string token)
    {
        lock (_lock)
        {
            if (!_screenTokens.Remove(token))
            {
                return;
            }
        }

        WriteInput($"revoke-screens {token}");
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
