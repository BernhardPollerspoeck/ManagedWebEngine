namespace ManagedWebEngine.Ipc;

/// <summary>
/// The GPU process of an engine (#1222), kept by the host: started from the GPU program (ManagedWebEngine.GpuProcess) on the
/// first use of WebGPU or WebGL by any renderer, it serves every renderer of the engine. When it ended (a driver crash, or
/// someone killed it) the renderers' connections break, their devices and WebGL contexts are lost, and the next connection a
/// renderer asks for starts it again.
/// </summary>
/// <param name="programPath">The GPU program (its .dll or executable).</param>
/// <param name="allowedIdentity">The sandboxed renderers' identity, which may connect to its pipe too (Windows).</param>
public sealed class GpuProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null)
    : HelperProcess("gpu", programPath, allowedIdentity, startTimeout);
