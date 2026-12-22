namespace ManagedWebEngine.Ipc;

/// <summary>
/// The media process of an engine (#1486), kept by the host: started from the media program (ManagedWebEngine.MediaProcess) on
/// the first use of a media element by any renderer, it serves every renderer of the engine with the system's media backend.
/// When it ended (a codec crash, or someone killed it) the renderers' connections break, their media elements report an
/// error, and the next connection a renderer asks for starts it again.
/// </summary>
/// <param name="programPath">The media program (its .dll or executable).</param>
/// <param name="allowedIdentity">The sandboxed renderers' identity, which may connect to its pipe too (Windows).</param>
public sealed class MediaProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null)
    : HelperProcess("media", programPath, allowedIdentity, startTimeout);
