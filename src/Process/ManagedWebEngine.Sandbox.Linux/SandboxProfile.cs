namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// Which process the Linux sandbox confines (#1464): each has its own seccomp list (<see cref="SeccompFilter.AllowedFor"/>),
/// namespaces and Landlock rules (<see cref="LauncherProgram"/>).
/// </summary>
public enum SandboxProfile : byte
{
    /// <summary>A renderer: no socket, no network, reads only the system, its program and its session folder, writes nowhere.</summary>
    Renderer,

    /// <summary>
    /// The network process: the host's network (no own network namespace), Internet sockets (its Unix domain sockets exist
    /// before its filter, which allows no new one), writes only in its session, cookie and cache folders; local files come
    /// opened from the host.
    /// </summary>
    Network,

    /// <summary>
    /// The GPU process: no network, only Unix domain stream sockets, the GPU's device files (/dev/dri) and /sys read-only, the
    /// Vulkan driver and loader files its environment names, writes only in its session folder.
    /// </summary>
    Gpu,
}
