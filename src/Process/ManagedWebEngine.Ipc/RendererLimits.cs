using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The resource limits of a renderer process: on Windows a job object with a per-process memory limit (the job closes with
/// the connection and then ends the process too), on Linux the process's data limit (RLIMIT_DATA, set with prlimit: the
/// committed private memory of the process, so the runtime's reserved but unused address space does not count). Other
/// systems get no limit.
/// </summary>
internal static partial class RendererLimits
{
    private const int RlimitData = 2;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitProcessMemory = 0x100;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    /// <summary>Limits the process's memory to <paramref name="bytes"/>; the result (a job on Windows) lives as long as the process should.</summary>
    public static IDisposable? Apply(Process process, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (OperatingSystem.IsLinux())
        {
            var limit = new RLimit { Current = (ulong)bytes, Maximum = (ulong)bytes };
            if (PrLimit(process.Id, RlimitData, ref limit, 0) != 0)
            {
                throw new IOException($"The memory limit of the renderer could not be set (errno {Marshal.GetLastPInvokeError()}).");
            }

            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            var job = CreateJobObjectW(0, 0);
            if (job == 0)
            {
                throw new IOException($"The renderer's job object could not be created (error {Marshal.GetLastPInvokeError()}).");
            }

            var info = new JobObjectExtendedLimit
            {
                LimitFlags = JobObjectLimitProcessMemory | JobObjectLimitKillOnJobClose,
                ProcessMemoryLimit = (nuint)bytes,
            };
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf<JobObjectExtendedLimit>())
                || !AssignProcessToJobObject(job, process.Handle))
            {
                var error = Marshal.GetLastPInvokeError();
                CloseHandle(job);
                throw new IOException($"The memory limit of the renderer could not be set (error {error}).");
            }

            return new Job(job);
        }

        return null;
    }

    [LibraryImport("libc", EntryPoint = "prlimit", SetLastError = true)]
    private static partial int PrLimit(int pid, int resource, ref RLimit newLimit, nint oldLimit);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateJobObjectW(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, ref JobObjectExtendedLimit info, int length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current;
        public ulong Maximum;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: JOBOBJECT_BASIC_LIMIT_INFORMATION, IO_COUNTERS and the memory limits, flattened.
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    private sealed class Job(nint handle) : IDisposable
    {
        private nint _handle = handle;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _handle, 0) is var handle and not 0)
            {
                CloseHandle(handle);
            }
        }
    }
}
