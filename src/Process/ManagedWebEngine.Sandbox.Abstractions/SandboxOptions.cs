namespace ManagedWebEngine.Sandbox;

/// <summary>How a renderer process is sandboxed (a host option, see the renderer process options of ManagedWebEngine.Ipc).</summary>
public sealed record SandboxOptions
{
    /// <summary>Whether renderers run sandboxed at all (default true). Platforms without a sandbox run them without one.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>What happens when the full sandbox is not available on this system (default <see cref="SandboxFallback.Warn"/>).</summary>
    public SandboxFallback Fallback { get; init; } = SandboxFallback.Warn;
}

/// <summary>What to do when the system does not allow the full sandbox (on Linux: unprivileged user namespaces are disabled).</summary>
public enum SandboxFallback : byte
{
    /// <summary>Write a warning to standard error and run the renderer with the rest of the sandbox (on Linux: the seccomp filter only).</summary>
    Warn,

    /// <summary>Do not start the renderer: its start fails, which the host sees as a renderer that did not start.</summary>
    Refuse,
}

/// <summary>
/// How far a running renderer is sandboxed. On Linux both sandboxed levels add a Landlock file ruleset where the kernel has
/// one; whether a renderer got it is reported on its own, next to the level (IpcEngineConnection.Landlock).
/// </summary>
public enum SandboxLevel : byte
{
    /// <summary>Not sandboxed (disabled, or no sandbox on this platform).</summary>
    None,

    /// <summary>Only the system call filter (Linux: no_new_privs and seccomp-bpf), the namespaces were not available.</summary>
    FilterOnly,

    /// <summary>The full sandbox (Linux: own user, network, PID, mount and IPC namespaces, a minimal mount view and the filter).</summary>
    Full,
}
