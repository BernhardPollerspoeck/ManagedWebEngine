using System.Diagnostics;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The GPU process of an engine (#1222), kept by the host: started from the GPU program (ManagedWebEngine.GpuProcess) on the
/// first use of WebGPU or WebGL by any renderer, it serves every renderer of the engine. When it ended (a driver crash, or
/// someone killed it) the renderers' connections break, their devices and WebGL contexts are lost, and the next connection a
/// renderer asks for starts it again.
/// </summary>
/// <param name="programPath">The GPU program (its .dll or executable).</param>
/// <param name="allowedIdentity">The sandboxed renderers' identity, which may connect to its pipe too (Windows).</param>
/// <param name="linuxSandbox">
/// On Linux it runs in its sandbox (#1464, by default on with the fallback <see cref="SandboxFallback.Warn"/>): its own seccomp
/// list, and through the sandbox launcher its namespaces (no network), /dev/dri and Landlock, writing only its session folder.
/// With <see cref="SandboxFallback.Refuse"/> and no namespaces it does not start, and the renderers get no GPU.
/// </param>
public sealed class GpuProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null, SandboxOptions? linuxSandbox = null)
    : HelperProcess("gpu", programPath, allowedIdentity, startTimeout)
{
    private readonly SandboxOptions _linuxSandbox = linuxSandbox ?? new SandboxOptions();

    protected override ProcessStartInfo Confine(ProcessStartInfo start, string sessionDirectory) =>
        IpcEngineConnection.SandboxedStart(ProgramPath, start, SandboxProfile.Gpu, _linuxSandbox, [sessionDirectory]);
}
