using ManagedWebEngine.Sandbox;

namespace ManagedWebEngine.Ipc;

/// <summary>How a renderer process is watched and limited (see <see cref="IpcEngineConnection.Start"/> and <see cref="RendererProcessManager"/>).</summary>
public sealed record RendererProcessOptions
{
    /// <summary>How often the host asks the renderer whether it still answers; null sends no heartbeat.</summary>
    public TimeSpan? HeartbeatInterval { get; init; }

    /// <summary>
    /// A renderer that has not answered for this long counts as unresponsive and is ended (default 10 s). Until its first
    /// message (while it builds its engine) it has at least 30 s.
    /// </summary>
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The memory limit of the renderer process in bytes, or null for none: a job object on Windows (per-process memory),
    /// RLIMIT_DATA on Linux. A renderer that needs more fails its allocation and ends, which the host sees as a crash.
    /// </summary>
    public long? MemoryLimitBytes { get; init; }

    /// <summary>
    /// The renderer's sandbox (default: on, with a warning when the full sandbox is not available). On Linux the renderer runs
    /// in its own user, network, PID, mount and IPC namespaces with a seccomp filter; where unprivileged user namespaces are
    /// disabled, <see cref="SandboxOptions.Fallback"/> decides: run with the filter only (warn) or do not start (refuse).
    /// </summary>
    public SandboxOptions Sandbox { get; init; } = new();
}
