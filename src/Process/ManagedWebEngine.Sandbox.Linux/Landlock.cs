using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// Landlock (Linux 5.13 and later): a file access ruleset the launcher applies to its own thread right before it executes
/// the renderer, so the renderer starts with it and keeps it (a Landlock domain survives execve and covers every thread the
/// renderer starts). The renderer may then read and execute only below the folders it is given and write nowhere: no file is
/// created, written, truncated, removed, renamed or linked. Its seccomp filter later denies the landlock calls, so the ruleset
/// cannot be changed from inside.
/// </summary>
public static class Landlock
{
    private const int CreateRulesetVersion = 1;
    private const int RulePathBeneath = 1;
    private const int OPath = 0x200000;
    private const int OCloexec = 0x80000;

    // The file system access rights (include/uapi/linux/landlock.h).
    private const ulong Execute = 1 << 0;
    private const ulong WriteFile = 1 << 1;
    private const ulong ReadFile = 1 << 2;
    private const ulong ReadDir = 1 << 3;
    private const ulong RemoveDir = 1 << 4;
    private const ulong RemoveFile = 1 << 5;
    private const ulong MakeDir = 1 << 7;
    private const ulong MakeReg = 1 << 8;
    private const ulong MakeSock = 1 << 9;
    private const ulong Refer = 1 << 13;
    private const ulong Truncate = 1 << 14;
    private const ulong IoctlDev = 1 << 15;

    // What a writable folder allows (the network and GPU processes, #1464): reading, and files, folders and sockets made,
    // written, renamed and removed below it; no devices, no links, nothing executed.
    private const ulong Writable = WriteFile | ReadFile | ReadDir | RemoveDir | RemoveFile | MakeDir | MakeReg | MakeSock | Refer | Truncate;

    // What a device allows (the GPU process's /dev/dri, #1464): reading, writing and the drivers' ioctls.
    private const ulong Device = WriteFile | ReadFile | ReadDir | IoctlDev;

    // The rights a rule on a single file may name.
    private const ulong FileRights = Execute | WriteFile | ReadFile | Truncate | IoctlDev;

    /// <summary>
    /// The Landlock ABI version of this kernel: 0 where there is none (an older kernel, Landlock not enabled, not Linux on
    /// x86-64 or arm64), 1 and up where it is there.
    /// </summary>
    public static int Abi { get; } = QueryAbi();

    // Every file system right the kernel's ABI knows is handled, so none of them is allowed outside the rules: ABI 1 has
    // execute up to make_sym (bits 0 to 12), ABI 2 adds refer, ABI 3 truncate, ABI 5 ioctl_dev (ABI 4 and 6 and later add
    // network and scope rights, not file ones).
    private static ulong Handled(int abi) => abi switch
    {
        >= 5 => (1UL << 16) - 1,
        >= 3 => (1UL << 15) - 1,
        2 => (1UL << 14) - 1,
        _ => (1UL << 13) - 1,
    };

    /// <summary>
    /// Restricts the calling thread (and what it executes) to reading and executing below <paramref name="readable"/>
    /// (folders, or single files) and, without <paramref name="writable"/> and <paramref name="devices"/>, to writing nowhere. Paths that do not exist are left out. Sets no_new_privs, which an
    /// unprivileged process needs for it. Throws <see cref="IOException"/> where the kernel refuses. <paramref name="writable"/>
    /// folders may also be written (files, folders and sockets in them), <paramref name="devices"/> (device folders or files)
    /// read, written and given ioctls.
    /// </summary>
    internal static unsafe void RestrictThread(IEnumerable<string> readable, IEnumerable<string>? writable = null, IEnumerable<string>? devices = null)
    {
        if (Abi < 1)
        {
            throw new IOException("Landlock is not available on this kernel.");
        }

        var numbers = Numbers;
        var attribute = Handled(Abi);
        // Only handled_access_fs: the kernel takes the shorter struct of ABI 1.
        var ruleset = (int)Native.Syscall3(numbers["landlock_create_ruleset"], (nint)(&attribute), sizeof(ulong), 0);
        if (ruleset < 0)
        {
            throw new IOException($"The Landlock ruleset could not be created ({Native.LastError()}).");
        }

        try
        {
            var rules = readable.Distinct().Select(p => (Path: p, Rights: Execute | ReadFile | ReadDir))
                .Concat((writable ?? []).Distinct().Select(p => (Path: p, Rights: Writable)))
                .Concat((devices ?? []).Distinct().Select(p => (Path: p, Rights: Device)));
            foreach (var (path, rights) in rules)
            {
                var folder = Directory.Exists(path);
                if (!folder && !File.Exists(path))
                {
                    continue;
                }

                var descriptor = Native.open(Native.Utf8(path), OPath | OCloexec);
                if (descriptor < 0)
                {
                    throw new IOException($"{path} could not be opened for the Landlock ruleset ({Native.LastError()}).");
                }

                try
                {
                    // A rule names only rights the ruleset handles, and a rule on a file only file rights (a readable file is not executed).
                    var allowed = (folder ? rights : rights & FileRights & ~Execute) & attribute;
                    var rule = new PathBeneath { AllowedAccess = allowed, ParentFd = descriptor };
                    if (Native.Syscall4(numbers["landlock_add_rule"], ruleset, RulePathBeneath, (nint)(&rule), 0) != 0)
                    {
                        throw new IOException($"The Landlock rule for {path} could not be added ({Native.LastError()}).");
                    }
                }
                finally
                {
                    Native.close(descriptor);
                }
            }

            if (Native.prctl(Native.PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0
                || Native.Syscall3(numbers["landlock_restrict_self"], ruleset, 0, 0) != 0)
            {
                throw new IOException($"The Landlock ruleset could not be applied ({Native.LastError()}).");
            }
        }
        finally
        {
            Native.close(ruleset);
        }
    }

    private static Dictionary<string, int> Numbers =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? SyscallNumbers.Arm64 : SyscallNumbers.X64;

    private static int QueryAbi()
    {
        if (!SeccompFilter.IsSupported)
        {
            return 0;
        }

        var version = Native.Syscall3(Numbers["landlock_create_ruleset"], 0, 0, CreateRulesetVersion);
        return version > 0 ? (int)version : 0;
    }

    /// <summary>struct landlock_path_beneath_attr (packed).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PathBeneath
    {
        public ulong AllowedAccess;
        public int ParentFd;
    }
}
