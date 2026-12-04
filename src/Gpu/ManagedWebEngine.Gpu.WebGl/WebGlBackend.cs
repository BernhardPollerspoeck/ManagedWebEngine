namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// The WebGL 1 backend on the platform's OpenGL ES through EGL: Mesa (llvmpipe without a GPU) on Linux, ANGLE of
/// Avalonia's package on Windows. <see cref="TryCreate"/> is null where EGL or GLES does not load; the composition roots
/// then pass no backend and <c>getContext('webgl')</c> returns null.
/// </summary>
public sealed class WebGlBackend : IWebGlBackend
{
    private readonly Egl _egl;

    private WebGlBackend(Egl egl) => _egl = egl;

    /// <summary>The backend, or null without EGL and GLES. <paramref name="eglLibrary"/> names another EGL library to load.</summary>
    public static WebGlBackend? TryCreate(string? eglLibrary = null) => Egl.Open(eglLibrary) is { } egl ? new WebGlBackend(egl) : null;

    public IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes)
    {
        if (_egl.CreateContext() is not var (context, surface))
        {
            return null;
        }

        try
        {
            _egl.MakeCurrent(context, surface);
            var gles = new NativeGles(_egl.GlProcAddress);
            return new WebGlContext(gles, width, height, attributes, () => _egl.MakeCurrent(context, surface),
                () => _egl.DestroyContext(context, surface));
        }
        catch (Exception exception) when (exception is InvalidOperationException or EntryPointNotFoundException)
        {
            _egl.DestroyContext(context, surface);
            return null;
        }
    }
}
