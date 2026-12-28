using System.Runtime.InteropServices;
using System.Text;

namespace ManagedWebEngine.Host.ScreenCapture;

/// <summary>
/// The X11 sources over the system's Xlib and XRandR (libX11.so.6, libXrandr.so.2; own P/Invoke, no C code): a display
/// connection of its own, the monitors, the client windows with their titles and previews by XGetImage. While it is open, an
/// error handler keeps X errors (a window that went away meanwhile) from ending the process.
/// </summary>
internal sealed unsafe partial class X11Display : IX11Source, IDisposable
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXrandr = "libXrandr.so.2";
    private const nuint XaWindow = 33;
    private const int ZPixmap = 2;
    private const int IsViewable = 2;

    private readonly nint _display;
    private readonly delegate* unmanaged<nint, nint, int> _previousHandler;

    private X11Display(nint display)
    {
        _display = display;
        _previousHandler = XSetErrorHandler(&IgnoreError);
        Root = XDefaultRootWindow(display);
        var screen = XDefaultScreen(display);
        RootWidth = XDisplayWidth(display, screen);
        RootHeight = XDisplayHeight(display, screen);
    }

    /// <summary>Opens the display of DISPLAY; null without one or without Xlib.</summary>
    public static X11Display? Open()
    {
        try
        {
            var display = XOpenDisplay(null);
            return display == 0 ? null : new X11Display(display);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public ulong Root { get; }

    public int RootWidth { get; }

    public int RootHeight { get; }

    public IReadOnlyList<X11Monitor> Monitors()
    {
        try
        {
            int count;
            var monitors = XRRGetMonitors(_display, (nuint)Root, 1, &count);
            if (monitors == 0)
            {
                return [];
            }

            try
            {
                var list = new List<X11Monitor>(count);
                for (var i = 0; i < count; i++)
                {
                    // XRRMonitorInfo: Atom name; Bool primary, automatic; int noutput, x, y, width, height, mwidth, mheight; RROutput *outputs.
                    var info = (byte*)monitors + i * 56;
                    var name = AtomName(*(nuint*)info);
                    var ints = (int*)(info + 8);
                    list.Add(new X11Monitor(name, ints[3], ints[4], ints[5], ints[6], ints[0] != 0));
                }

                return list;
            }
            finally
            {
                XRRFreeMonitors(monitors);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    public IReadOnlyList<ulong> ClientWindows()
    {
        var property = Property((nuint)Root, "_NET_CLIENT_LIST", XaWindow);
        if (property.Data == 0)
        {
            return [];
        }

        try
        {
            // Format 32 comes as C longs.
            return property.Format == 32 ? [.. new ReadOnlySpan<nuint>((void*)property.Data, property.Count).ToArray().Select(id => (ulong)id)] : [];
        }
        finally
        {
            XFree(property.Data);
        }
    }

    public X11Window? Window(ulong window)
    {
        // XWindowAttributes (136 bytes on LP64): width at 8, height at 12, map_state at 92.
        var attributes = stackalloc byte[256];
        if (XGetWindowAttributes(_display, (nuint)window, attributes) == 0)
        {
            return null;
        }

        return new X11Window(Title(window), *(int*)(attributes + 8), *(int*)(attributes + 12), *(int*)(attributes + 92) == IsViewable);
    }

    public ScreenCaptureThumbnail? Thumbnail(ulong drawable, int x, int y, int width, int height, int maxWidth, int maxHeight)
    {
        var image = XGetImage(_display, (nuint)drawable, x, y, (uint)width, (uint)height, nuint.MaxValue, ZPixmap);
        if (image == 0)
        {
            return null;
        }

        try
        {
            // XImage: width 0, height 4, data 16, byte_order 24, bytes_per_line 44, bits_per_pixel 48.
            var bytes = (byte*)image;
            var data = *(byte**)(bytes + 16);
            var stride = *(int*)(bytes + 44);
            if (data is null || *(int*)(bytes + 48) != 32 || *(int*)(bytes + 24) != 0)
            {
                return null;
            }

            var w = *(int*)bytes;
            var h = *(int*)(bytes + 4);
            return X11CaptureSources.Scale(new ReadOnlySpan<byte>(data, stride * h), w, h, stride, maxWidth, maxHeight);
        }
        finally
        {
            // XDestroyImage is a macro: the image's own destroy_image function (f.destroy_image at 96).
            var destroy = *(delegate* unmanaged<nint, int>*)((byte*)image + 96);
            destroy(image);
        }
    }

    public void Dispose()
    {
        XSetErrorHandler(_previousHandler);
        XCloseDisplay(_display);
    }

    // The window's title: _NET_WM_NAME (UTF-8), else WM_NAME.
    private string Title(ulong window)
    {
        var property = Property((nuint)window, "_NET_WM_NAME", Atom("UTF8_STRING"));
        if (property.Data != 0)
        {
            try
            {
                if (property.Format == 8 && property.Count > 0)
                {
                    return Encoding.UTF8.GetString((byte*)property.Data, property.Count);
                }
            }
            finally
            {
                XFree(property.Data);
            }
        }

        byte* name;
        if (XFetchName(_display, (nuint)window, &name) != 0 && name is not null)
        {
            try
            {
                return Marshal.PtrToStringUTF8((nint)name) ?? string.Empty;
            }
            finally
            {
                XFree((nint)name);
            }
        }

        return string.Empty;
    }

    private (nint Data, int Format, int Count) Property(nuint window, string name, nuint type)
    {
        nuint actualType, count, after;
        int format;
        nint data;
        var status = XGetWindowProperty(_display, window, Atom(name), 0, 1 << 20, 0, type, &actualType, &format, &count, &after, &data);
        return status != 0 || data == 0 ? (0, 0, 0) : (data, format, (int)count);
    }

    private nuint Atom(string name) => XInternAtom(_display, name, 0);

    private string AtomName(nuint atom)
    {
        var name = XGetAtomName(_display, atom);
        if (name == 0)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUTF8(name) ?? string.Empty;
        }
        finally
        {
            XFree(name);
        }
    }

    [UnmanagedCallersOnly]
    private static int IgnoreError(nint display, nint error) => 0;

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(LibX11)]
    private static partial delegate* unmanaged<nint, nint, int> XSetErrorHandler(delegate* unmanaged<nint, nint, int> handler);

    [LibraryImport(LibX11)]
    private static partial ulong XDefaultRootWindow(nint display);

    [LibraryImport(LibX11)]
    private static partial int XDefaultScreen(nint display);

    [LibraryImport(LibX11)]
    private static partial int XDisplayWidth(nint display, int screen);

    [LibraryImport(LibX11)]
    private static partial int XDisplayHeight(nint display, int screen);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint XInternAtom(nint display, string name, int onlyIfExists);

    [LibraryImport(LibX11)]
    private static partial nint XGetAtomName(nint display, nuint atom);

    [LibraryImport(LibX11)]
    private static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint type,
        nuint* actualType, int* actualFormat, nuint* count, nuint* bytesAfter, nint* data);

    [LibraryImport(LibX11)]
    private static partial int XFetchName(nint display, nuint window, byte** name);

    [LibraryImport(LibX11)]
    private static partial int XGetWindowAttributes(nint display, nuint window, byte* attributes);

    [LibraryImport(LibX11)]
    private static partial nint XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planeMask, int format);

    [LibraryImport(LibX11)]
    private static partial int XFree(nint data);

    [LibraryImport(LibXrandr)]
    private static partial nint XRRGetMonitors(nint display, nuint window, int active, int* count);

    [LibraryImport(LibXrandr)]
    private static partial void XRRFreeMonitors(nint monitors);
}
