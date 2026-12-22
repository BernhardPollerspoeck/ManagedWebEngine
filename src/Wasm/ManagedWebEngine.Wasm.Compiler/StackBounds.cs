using System.Runtime.InteropServices;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The lowest address of the calling thread's stack, asked from the operating system (Windows:
/// GetCurrentThreadStackLimits; Linux: pthread_getattr_np). 0 when it is unknown (another platform, or the call failed,
/// for example without /proc for the main thread in a sandbox); <see cref="Ops"/> then falls back to the runtime's check.
/// </summary>
internal static unsafe partial class StackBounds
{
    public static nuint QueryLowestAddress() => QueryLowestAddress(out _);

    /// <summary>The lowest address and the size of the calling thread's stack (0 and 0 when unknown).</summary>
    public static nuint QueryLowestAddress(out nuint size)
    {
        size = 0;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                GetCurrentThreadStackLimits(out var low, out var high);
                size = high - low;
                return low;
            }

            if (OperatingSystem.IsLinux())
            {
                // pthread_attr_t is 56 bytes on x64 and 64 on arm64 (glibc), 36/56 on musl: a larger buffer fits all.
                var attributes = stackalloc byte[256];
                if (pthread_getattr_np(pthread_self(), attributes) != 0)
                {
                    return 0;
                }

                try
                {
                    if (pthread_attr_getstack(attributes, out var address, out var length) != 0)
                    {
                        return 0;
                    }

                    size = length;
                    return (nuint)address;
                }
                finally
                {
                    pthread_attr_destroy(attributes);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return 0;
    }

    [LibraryImport("kernel32")]
    private static partial void GetCurrentThreadStackLimits(out nuint lowLimit, out nuint highLimit);

    [LibraryImport("libc")]
    private static partial nint pthread_self();

    [LibraryImport("libc")]
    private static partial int pthread_getattr_np(nint thread, byte* attributes);

    [LibraryImport("libc")]
    private static partial int pthread_attr_getstack(byte* attributes, out nint address, out nuint size);

    [LibraryImport("libc")]
    private static partial int pthread_attr_destroy(byte* attributes);
}
