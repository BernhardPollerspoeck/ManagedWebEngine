using System.Runtime.InteropServices;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The signal mask of a program that ends on Ctrl+C and SIGTERM (#1440). A process inherits the signal mask of the thread
/// that started it: started from a thread that blocks SIGINT (a thread created by native code often blocks all signals, and
/// threads it creates inherit that), the signal stays pending and PosixSignalRegistration's handler never runs. Signals
/// the parent ignores stay ignored, as the shell's background jobs expect.
/// </summary>
internal static class SignalMask
{
    private const int SigUnblock = 1;
    private const int SigInt = 2;
    private const int SigTerm = 15;

    /// <summary>Unblocks SIGINT and SIGTERM for the calling thread and the threads it starts (Linux; elsewhere nothing).</summary>
    public static void UnblockInterruptAndTerminate()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // sigset_t of glibc and musl: 1024 bits.
        var set = new byte[128];
        if (SigEmptySet(set) != 0 || SigAddSet(set, SigInt) != 0 || SigAddSet(set, SigTerm) != 0)
        {
            return;
        }

        PthreadSigMask(SigUnblock, set, null);
    }

    [DllImport("libc", EntryPoint = "sigemptyset")]
    private static extern int SigEmptySet(byte[] set);

    [DllImport("libc", EntryPoint = "sigaddset")]
    private static extern int SigAddSet(byte[] set, int signal);

    [DllImport("libc", EntryPoint = "pthread_sigmask")]
    private static extern int PthreadSigMask(int how, byte[] set, byte[]? oldSet);
}
