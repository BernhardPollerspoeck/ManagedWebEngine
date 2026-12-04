using System.Runtime.InteropServices;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// EGL by own P/Invoke: the display (Mesa's surfaceless platform on Linux, ANGLE's D3D11 display on Windows), a GLES 2
/// config, and one context per canvas, current on the engine thread when it is used. ANGLE's av_libglesv2 of Avalonia's
/// package exports its EGL entry points as "EGL_Name" instead of "eglName"; the loader maps the names.
/// </summary>
internal sealed unsafe class Egl
{
    private const int EglNone = 0x3038, EglExtensions = 0x3055, EglRenderableType = 0x3040, EglOpenGlEs2Bit = 4, EglOpenGlEs3Bit = 0x40, EglSurfaceType = 0x3033,
        EglPbufferBit = 1, EglRedSize = 0x3024, EglGreenSize = 0x3023, EglBlueSize = 0x3022, EglAlphaSize = 0x3021, EglWidth = 0x3057,
        EglHeight = 0x3056, EglContextClientVersion = 0x3098, EglOpenGlEsApi = 0x30A0, EglPlatformSurfacelessMesa = 0x31DD,
        EglPlatformAngle = 0x3202, EglPlatformAngleType = 0x3203, EglPlatformAngleTypeD3D11 = 0x3208;

    [ThreadStatic]
    private static nint _current;

    private readonly nint _egl;
    private readonly nint _gles;
    private readonly bool _angleNames;
    private readonly nint _display;
    private readonly nint _config;

    // A config that also renders OpenGL ES 3 (WebGL 2, #1221); zero where the display has none.
    private readonly nint _config3;
    private readonly bool _surfaceless;

    private readonly delegate* unmanaged<byte*, nint> _getProcAddress;
    private readonly delegate* unmanaged<nint, nint, nint, int*, nint> _createContext;
    private readonly delegate* unmanaged<nint, nint, int> _destroyContext;
    private readonly delegate* unmanaged<nint, nint, int*, nint> _createPbufferSurface;
    private readonly delegate* unmanaged<nint, nint, int> _destroySurface;
    private readonly delegate* unmanaged<nint, nint, nint, nint, int> _makeCurrent;

    private Egl(nint egl, nint gles, bool angleNames)
    {
        _egl = egl;
        _gles = gles;
        _angleNames = angleNames;
        _getProcAddress = (delegate* unmanaged<byte*, nint>)Export("eglGetProcAddress");
        _createContext = (delegate* unmanaged<nint, nint, nint, int*, nint>)Export("eglCreateContext");
        _destroyContext = (delegate* unmanaged<nint, nint, int>)Export("eglDestroyContext");
        _createPbufferSurface = (delegate* unmanaged<nint, nint, int*, nint>)Export("eglCreatePbufferSurface");
        _destroySurface = (delegate* unmanaged<nint, nint, int>)Export("eglDestroySurface");
        _makeCurrent = (delegate* unmanaged<nint, nint, nint, nint, int>)Export("eglMakeCurrent");
        var getDisplay = (delegate* unmanaged<nint, nint>)Export("eglGetDisplay");
        var initialize = (delegate* unmanaged<nint, int*, int*, int>)Export("eglInitialize");
        var bindApi = (delegate* unmanaged<int, int>)Export("eglBindAPI");
        var chooseConfig = (delegate* unmanaged<nint, int*, nint*, int, int*, int>)Export("eglChooseConfig");
        var queryString = (delegate* unmanaged<nint, int, byte*>)Export("eglQueryString");

        var clientExtensions = Marshal.PtrToStringUTF8((nint)queryString(0, EglExtensions)) ?? "";
        var getPlatformDisplay = (delegate* unmanaged<int, nint, int*, nint>)ProcAddress("eglGetPlatformDisplayEXT");
        if (angleNames && getPlatformDisplay != null)
        {
            int* attributes = stackalloc int[] { EglPlatformAngleType, EglPlatformAngleTypeD3D11, EglNone };
            _display = getPlatformDisplay(EglPlatformAngle, 0, attributes);
        }
        else if (clientExtensions.Contains("EGL_MESA_platform_surfaceless", StringComparison.Ordinal) && getPlatformDisplay != null)
        {
            _display = getPlatformDisplay(EglPlatformSurfacelessMesa, 0, null);
        }

        if (_display == 0)
        {
            _display = getDisplay(0);
        }

        int major, minor;
        if (_display == 0 || initialize(_display, &major, &minor) == 0 || bindApi(EglOpenGlEsApi) == 0)
        {
            throw new InvalidOperationException("EGL has no display.");
        }

        var displayExtensions = Marshal.PtrToStringUTF8((nint)queryString(_display, EglExtensions)) ?? "";
        _surfaceless = displayExtensions.Contains("EGL_KHR_surfaceless_context", StringComparison.Ordinal);
        int* configAttributes = stackalloc int[]
        {
            EglRenderableType, EglOpenGlEs2Bit, EglSurfaceType, _surfaceless ? 0 : EglPbufferBit, EglRedSize, 8, EglGreenSize, 8,
            EglBlueSize, 8, EglAlphaSize, 8, EglNone,
        };
        nint config;
        int count;
        if (chooseConfig(_display, configAttributes, &config, 1, &count) == 0 || count == 0)
        {
            throw new InvalidOperationException("EGL has no GLES 2 config.");
        }

        _config = config;
        configAttributes[1] = EglOpenGlEs2Bit | EglOpenGlEs3Bit;
        if (chooseConfig(_display, configAttributes, &config, 1, &count) != 0 && count > 0)
        {
            _config3 = config;
        }
    }

    /// <summary>The platform's EGL, or null if it does not load or has no display (then WebGL is off).</summary>
    public static Egl? Open(string? library = null)
    {
        var windows = OperatingSystem.IsWindows();
        library ??= windows ? "av_libglesv2" : "libEGL.so.1";
        if (!NativeLibrary.TryLoad(library, typeof(Egl).Assembly, null, out var egl))
        {
            return null;
        }

        var gles = egl;
        if (!windows && !NativeLibrary.TryLoad("libGLESv2.so.2", typeof(Egl).Assembly, null, out gles))
        {
            return null;
        }

        try
        {
            return new Egl(egl, gles, windows);
        }
        catch (Exception exception) when (exception is InvalidOperationException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private nint Export(string name)
    {
        var exported = _angleNames ? "EGL_" + name[3..] : name;
        return NativeLibrary.TryGetExport(_egl, exported, out var address) ? address : throw new EntryPointNotFoundException(exported);
    }

    private nint ProcAddress(string name)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            return _getProcAddress(text);
        }
    }

    /// <summary>A GL entry point: an export of the GLES library, else what eglGetProcAddress gives.</summary>
    public nint GlProcAddress(string name) =>
        NativeLibrary.TryGetExport(_gles, name, out var address) ? address : ProcAddress(name);

    /// <summary>
    /// A new GLES 2 context, or GLES 3 for WebGL 2, that shares nothing (WebGL objects never cross contexts), with its surface.
    /// </summary>
    public (nint Context, nint Surface)? CreateContext(int clientVersion = 2)
    {
        var config = clientVersion == 3 ? _config3 : _config;
        if (config == 0)
        {
            return null;
        }

        int* attributes = stackalloc int[] { EglContextClientVersion, clientVersion, EglNone };
        var context = _createContext(_display, config, 0, attributes);
        if (context == 0)
        {
            return null;
        }

        nint surface = 0;
        if (!_surfaceless)
        {
            int* pbuffer = stackalloc int[] { EglWidth, 1, EglHeight, 1, EglNone };
            surface = _createPbufferSurface(_display, config, pbuffer);
            if (surface == 0)
            {
                _destroyContext(_display, context);
                return null;
            }
        }

        return (context, surface);
    }

    public void MakeCurrent(nint context, nint surface)
    {
        if (_current == context)
        {
            return;
        }

        if (_makeCurrent(_display, surface, surface, context) == 0)
        {
            throw new InvalidOperationException("eglMakeCurrent failed.");
        }

        _current = context;
    }

    public void DestroyContext(nint context, nint surface)
    {
        if (_current == context)
        {
            _makeCurrent(_display, 0, 0, 0);
            _current = 0;
        }

        if (surface != 0)
        {
            _destroySurface(_display, surface);
        }

        _destroyContext(_display, context);
    }
}
