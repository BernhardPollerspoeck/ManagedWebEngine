namespace ManagedWebEngine.Sandbox;

/// <summary>
/// Starts a process (a renderer) confined by the operating system: it reaches only what <see cref="SandboxStartInfo"/> hands
/// it (inherited handles, readable and writable folders) and the channels that grant <see cref="ChannelIdentity"/> access.
/// The process boundary (ManagedWebEngine.Ipc) uses it; the host's composition root decides which sandbox, or none.
/// </summary>
public interface IProcessSandbox
{
    /// <summary>
    /// The identity the confined processes run as, in the system's string form (the AppContainer SID on Windows), which a
    /// channel they open by name (the network process's pipe) must grant access to; null when the sandbox needs no grant.
    /// </summary>
    string? ChannelIdentity { get; }

    /// <summary>
    /// Starts the program confined and returns it running. Throws <see cref="IOException"/> when it cannot be started.
    /// </summary>
    SandboxedProcess Start(SandboxStartInfo start);
}

/// <summary>What a confined process gets.</summary>
public sealed record SandboxStartInfo
{
    /// <summary>The program (an executable).</summary>
    public required string FileName { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The whole environment of the process.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    /// <summary>The working folder; it should be one of <see cref="ReadableFolders"/>.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// The handles the process inherits, and no others (the value of each handle stays the same in the process). They need not
    /// be inheritable: the sandbox makes them so only while it starts the process.
    /// </summary>
    public IReadOnlyList<nint> InheritedHandles { get; init; } = [];

    /// <summary>Folders the process may read and run files from (its program, its runtime).</summary>
    public IReadOnlyList<string> ReadableFolders { get; init; } = [];

    /// <summary>Folders the process may create, write and delete files in (its frames).</summary>
    public IReadOnlyList<string> WritableFolders { get; init; } = [];

    /// <summary>The memory limit of the process in bytes, or null for none.</summary>
    public long? MemoryLimitBytes { get; init; }
}

/// <summary>
/// A started confined process: its <paramref name="ProcessId"/>, and <paramref name="Confinement"/> (a job object on
/// Windows), which must live as long as the process and keeps its id from being reused meanwhile; disposing it ends the process.
/// </summary>
public sealed record SandboxedProcess(int ProcessId, IDisposable? Confinement);
