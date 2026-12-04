using ManagedWebEngine.Images;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// One WebGLRenderingContext: WebGL 1.0's validation (section 6) in front of a <see cref="Gles"/>. It keeps what the
/// checks need (objects and their owner, bindings, buffer sizes, an element buffer's indices, texture levels, attachments,
/// attribute pointers, a program's active attributes and uniforms) and calls the driver only with valid arguments. The
/// default framebuffer is an own framebuffer object of the canvas's size; <see cref="Present"/> reads it back.
/// </summary>
internal sealed partial class WebGlContext : IWebGlContext
{
    private const int MaxConsoleWarnings = 32;

    private readonly Gles _gl;
    private readonly Action _makeCurrent;
    private readonly Action _destroy;
    private readonly HashSet<string> _enabledExtensions = new(StringComparer.Ordinal);
    private readonly List<string> _supported = [];
    private int _error;
    private int _warnings;
    private bool _lost;
    private bool _lostReported;
    private bool _disposed;
    private int _generation;

    // The own default framebuffer.
    private uint _fbo, _colorBuffer, _depthBuffer, _stencilBuffer;
    private bool _clearBeforeDraw;

    // Limits of the driver.
    private int _maxVertexAttribs, _maxTextureSize, _maxCubeSize, _maxRenderbufferSize, _maxTextureUnits;
    private int _maxDrawingBufferWidth, _maxDrawingBufferHeight;

    // The canvas's size as last asked for; the drawing buffer may be smaller.
    private (int Width, int Height) _requested;

    /// <summary>The most pixels a drawing buffer gets (4096×4096, 64 MiB of RGBA): read back every frame it is drawn.</summary>
    public const long MaxDrawingBufferPixels = 4096L * 4096;

    public WebGlContext(Gles gl, int width, int height, WebGlContextAttributes requested, Action makeCurrent, Action destroy, bool webgl2 = false)
    {
        _gl = gl;
        _webgl2 = webgl2;
        _makeCurrent = makeCurrent;
        _destroy = destroy;
        _requested = (width, height);
        Attributes = requested with { Antialias = false };
        _makeCurrent();
        var driver = gl.Extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (webgl2)
        {
            // WebGL 2: float textures, 32-bit indices, derivatives and instancing are core; these three stay extensions.
            if (driver.Contains("GL_EXT_color_buffer_float"))
            {
                _supported.Add("EXT_color_buffer_float");
            }

            if (driver.Contains("GL_OES_texture_float_linear"))
            {
                _supported.Add("OES_texture_float_linear");
            }
        }
        else if (driver.Contains("GL_OES_texture_float"))
        {
            _supported.Add("OES_texture_float");
        }

        if (!webgl2 && driver.Contains("GL_OES_element_index_uint"))
        {
            _supported.Add("OES_element_index_uint");
        }

        if (!webgl2 && driver.Contains("GL_OES_standard_derivatives"))
        {
            _supported.Add("OES_standard_derivatives");
        }

        if (!webgl2 && gl.HasInstancing)
        {
            _supported.Add("ANGLE_instanced_arrays");
        }

        _supported.Add("WEBGL_lose_context");
        if (driver.Contains("GL_EXT_texture_filter_anisotropic"))
        {
            _supported.Add("EXT_texture_filter_anisotropic");
        }

        _packedDepthStencil = webgl2 || driver.Contains("GL_OES_packed_depth_stencil");
        _rgba8 = webgl2 || driver.Contains("GL_OES_rgb8_rgba8") || driver.Contains("GL_ARM_rgba8");
        Initialize();
    }

    private readonly bool _packedDepthStencil;
    private readonly bool _rgba8;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public WebGlContextAttributes Attributes { get; }

    public Action<string>? Warning { get; set; }

    public bool IsContextLost => _lost;

    // In the process of its GPU, nothing outside loses it (#1222).
    public event Action? Lost
    {
        add { }
        remove { }
    }

    public IReadOnlyList<string> SupportedExtensions => _lost ? [] : _supported;

    private void Initialize()
    {
        _maxVertexAttribs = GetInt(Gl.MaxVertexAttribs, 8);
        _maxTextureSize = GetInt(Gl.MaxTextureSize, 2048);
        _maxCubeSize = GetInt(Gl.MaxCubeMapTextureSize, 2048);
        _maxRenderbufferSize = GetInt(Gl.MaxRenderbufferSize, 2048);
        _maxTextureUnits = GetInt(Gl.MaxCombinedTextureImageUnits, 8);
        Span<int> viewport = stackalloc int[2];
        _gl.GetIntegerv(Gl.MaxViewportDims, viewport);
        _maxDrawingBufferWidth = Math.Min(_maxRenderbufferSize, viewport[0] > 0 ? viewport[0] : _maxRenderbufferSize);
        _maxDrawingBufferHeight = Math.Min(_maxRenderbufferSize, viewport[1] > 0 ? viewport[1] : _maxRenderbufferSize);
        _attribs = new VertexAttrib[_maxVertexAttribs];
        for (var i = 0; i < _attribs.Length; i++)
        {
            _attribs[i] = new VertexAttrib();
        }

        _textureUnits = new (GlTexture? Tex2D, GlTexture? Cube, GlTexture? Tex3D, GlTexture? Array)[_maxTextureUnits];
        _activeUnit = 0;
        _arrayBuffer = _elementBuffer = null;
        _framebuffer = null;
        _renderbuffer = null;
        _program = null;
        _flipY = _premultiply = false;
        _unpackAlignment = _packAlignment = 4;
        _colorspaceConversion = Gl.BrowserDefaultWebGl;
        _enabledExtensions.Clear();
        InitializeWebGl2();
        CreateDrawingBuffer();
    }

    private int GetInt(int pname, int fallback)
    {
        Span<int> value = stackalloc int[1];
        _gl.GetIntegerv(pname, value);
        return value[0] > 0 ? value[0] : fallback;
    }

    private void CreateDrawingBuffer()
    {
        (Width, Height) = DrawingBufferSize();
        _fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(Gl.Framebuffer, _fbo);
        _colorBuffer = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(Gl.Renderbuffer, _colorBuffer);
        _gl.RenderbufferStorage(Gl.Renderbuffer, _rgba8 ? Gl.Rgba8Oes : Gl.Rgba4, Width, Height);
        _gl.FramebufferRenderbuffer(Gl.Framebuffer, Gl.ColorAttachment0, Gl.Renderbuffer, _colorBuffer);
        if (Attributes.Depth || Attributes.Stencil)
        {
            if (_packedDepthStencil)
            {
                _depthBuffer = _gl.GenRenderbuffer();
                _gl.BindRenderbuffer(Gl.Renderbuffer, _depthBuffer);
                _gl.RenderbufferStorage(Gl.Renderbuffer, Gl.Depth24Stencil8Oes, Width, Height);
                _gl.FramebufferRenderbuffer(Gl.Framebuffer, Gl.DepthAttachment, Gl.Renderbuffer, _depthBuffer);
                _gl.FramebufferRenderbuffer(Gl.Framebuffer, Gl.StencilAttachment, Gl.Renderbuffer, _depthBuffer);
            }
            else
            {
                if (Attributes.Depth)
                {
                    _depthBuffer = _gl.GenRenderbuffer();
                    _gl.BindRenderbuffer(Gl.Renderbuffer, _depthBuffer);
                    _gl.RenderbufferStorage(Gl.Renderbuffer, Gl.DepthComponent16, Width, Height);
                    _gl.FramebufferRenderbuffer(Gl.Framebuffer, Gl.DepthAttachment, Gl.Renderbuffer, _depthBuffer);
                }

                if (Attributes.Stencil)
                {
                    _stencilBuffer = _gl.GenRenderbuffer();
                    _gl.BindRenderbuffer(Gl.Renderbuffer, _stencilBuffer);
                    _gl.RenderbufferStorage(Gl.Renderbuffer, Gl.StencilIndex8, Width, Height);
                    _gl.FramebufferRenderbuffer(Gl.Framebuffer, Gl.StencilAttachment, Gl.Renderbuffer, _stencilBuffer);
                }
            }
        }

        _gl.BindRenderbuffer(Gl.Renderbuffer, 0);
        _gl.Viewport(0, 0, Width, Height);
        ClearDrawingBuffer();
    }

    private void DestroyDrawingBuffer()
    {
        _gl.DeleteFramebuffer(_fbo);
        _gl.DeleteRenderbuffer(_colorBuffer);
        if (_depthBuffer != 0)
        {
            _gl.DeleteRenderbuffer(_depthBuffer);
        }

        if (_stencilBuffer != 0)
        {
            _gl.DeleteRenderbuffer(_stencilBuffer);
        }

        _fbo = _colorBuffer = _depthBuffer = _stencilBuffer = 0;
    }

    public bool Resize(int width, int height)
    {
        if (_disposed || _requested == (width, height))
        {
            return false;
        }

        _makeCurrent();
        _requested = (width, height);
        DestroyDrawingBuffer();
        CreateDrawingBuffer();
        RestoreFramebufferBindings();
        _gl.BindRenderbuffer(Gl.Renderbuffer, _renderbuffer?.Name ?? 0);
        return true;
    }

    /// <summary>
    /// The drawing buffer's size for the canvas's size: at least 1×1, at most the driver's renderbuffer and viewport limits
    /// and <see cref="MaxDrawingBufferPixels"/>, scaled down with its aspect ratio kept, as Chrome does (WebGL 1.0, section 2.2).
    /// </summary>
    private (int Width, int Height) DrawingBufferSize()
    {
        double width = Math.Max(_requested.Width, 1), height = Math.Max(_requested.Height, 1);
        var scale = Math.Min(1, Math.Min(_maxDrawingBufferWidth / width, _maxDrawingBufferHeight / height));
        scale = Math.Min(scale, Math.Sqrt(MaxDrawingBufferPixels / (width * height)));
        return (Math.Clamp((int)Math.Floor(width * scale), 1, _maxDrawingBufferWidth),
            Math.Clamp((int)Math.Floor(height * scale), 1, _maxDrawingBufferHeight));
    }

    // Clears the default framebuffer with the initial clear values, whatever the page set (masks, scissor, clear values).
    private void ClearDrawingBuffer()
    {
        ClearWithDefaults(_fbo, Gl.ColorBufferBit | Gl.DepthBufferBit | Gl.StencilBufferBit);
        _clearBeforeDraw = false;
    }

    // Clears the buffers of <paramref name="mask"/> of a framebuffer to zero colour, depth 1 and stencil 0, and restores the
    // page's clear state, masks, scissor test and framebuffer binding.
    private void ClearWithDefaults(uint framebuffer, int mask)
    {
        Span<float> color = stackalloc float[4];
        Span<byte> colorMask = stackalloc byte[4];
        Span<float> depth = stackalloc float[1];
        Span<byte> depthMask = stackalloc byte[1];
        Span<int> stencil = stackalloc int[3];
        _gl.GetFloatv(Gl.ColorClearValue, color);
        _gl.GetBooleanv(Gl.ColorWritemask, colorMask);
        _gl.GetFloatv(Gl.DepthClearValue, depth);
        _gl.GetBooleanv(Gl.DepthWritemask, depthMask);
        _gl.GetIntegerv(Gl.StencilClearValue, stencil[..1]);
        _gl.GetIntegerv(Gl.StencilWritemask, stencil.Slice(1, 1));
        _gl.GetIntegerv(Gl.StencilBackWritemask, stencil.Slice(2, 1));
        var scissor = _gl.IsEnabled(Gl.ScissorTest);
        _gl.BindFramebuffer(Gl.Framebuffer, framebuffer);
        _gl.Disable(Gl.ScissorTest);
        _gl.ClearColor(0, 0, 0, 0);
        _gl.ColorMask(true, true, true, true);
        _gl.ClearDepthf(1);
        _gl.DepthMask(true);
        _gl.ClearStencil(0);
        _gl.StencilMask(0xFFFFFFFF);
        _gl.Clear(mask);
        _gl.ClearColor(color[0], color[1], color[2], color[3]);
        _gl.ColorMask(colorMask[0] != 0, colorMask[1] != 0, colorMask[2] != 0, colorMask[3] != 0);
        _gl.ClearDepthf(depth[0]);
        _gl.DepthMask(depthMask[0] != 0);
        _gl.ClearStencil(stencil[0]);
        _gl.StencilMaskSeparate(Gl.Front, (uint)stencil[1]);
        _gl.StencilMaskSeparate(Gl.Back, (uint)stencil[2]);
        if (scissor)
        {
            _gl.Enable(Gl.ScissorTest);
        }

        RestoreFramebufferBindings();
    }

    // Before a call that draws into the default framebuffer: the buffer the last frame showed is cleared first, unless
    // preserveDrawingBuffer (WebGL 1.0, section 2.2).
    private void BeforeDraw()
    {
        if (_clearBeforeDraw && _framebuffer is null)
        {
            ClearDrawingBuffer();
        }
    }

    public Bitmap? Snapshot() => ReadBack();

    public Bitmap? Present()
    {
        var bitmap = ReadBack();
        if (bitmap is not null && !Attributes.PreserveDrawingBuffer)
        {
            _clearBeforeDraw = true;
        }

        return bitmap;
    }

    // The default framebuffer's pixels as BGRA8 premultiplied, top row first.
    private Bitmap? ReadBack()
    {
        if (_lost || _disposed)
        {
            return null;
        }

        _makeCurrent();
        if (_clearBeforeDraw)
        {
            // The buffer is cleared before the next drawing call: transparent, or opaque black without alpha.
            var cleared = new byte[(long)Width * Height * 4];
            if (!Attributes.Alpha)
            {
                for (var i = 3; i < cleared.Length; i += 4)
                {
                    cleared[i] = 255;
                }
            }

            return new Bitmap(Width, Height, Width * 4, cleared);
        }

        var rgba = new byte[(long)Width * Height * 4];
        _gl.BindFramebuffer(Gl.Framebuffer, _fbo);
        if (_webgl2 && _defaultReadBuffer != Gl.BackName)
        {
            _gl.ReadBuffer(Gl.ColorAttachment0);
        }

        _gl.PixelStorei(Gl.PackAlignment, 4);
        _gl.ReadPixels(0, 0, Width, Height, Gl.Rgba, Gl.UnsignedByte, rgba);
        _gl.PixelStorei(Gl.PackAlignment, _packAlignment);
        if (_webgl2 && _defaultReadBuffer != Gl.BackName)
        {
            _gl.ReadBuffer(Gl.NoneName);
        }

        RestoreFramebufferBindings();
        var bgra = new byte[rgba.Length];
        var row = Width * 4;
        for (var y = 0; y < Height; y++)
        {
            var source = (Height - 1 - y) * row;
            var target = y * row;
            for (var x = 0; x < row; x += 4)
            {
                int r = rgba[source + x], g = rgba[source + x + 1], b = rgba[source + x + 2], a = rgba[source + x + 3];
                if (!Attributes.Alpha)
                {
                    a = 255;
                }
                else if (!Attributes.PremultipliedAlpha)
                {
                    r = r * a / 255;
                    g = g * a / 255;
                    b = b * a / 255;
                }
                else
                {
                    // Premultiplied content can not have colour above alpha; clamp what the page wrote anyway.
                    r = Math.Min(r, a);
                    g = Math.Min(g, a);
                    b = Math.Min(b, a);
                }

                bgra[target + x] = (byte)b;
                bgra[target + x + 1] = (byte)g;
                bgra[target + x + 2] = (byte)r;
                bgra[target + x + 3] = (byte)a;
            }
        }

        return new Bitmap(Width, Height, row, bgra);
    }

    public bool EnableExtension(string name)
    {
        if (_lost || !_supported.Contains(name))
        {
            return false;
        }

        _enabledExtensions.Add(name);
        return true;
    }

    // In WebGL 2 the features of these WebGL 1 extensions are core.
    private bool Has(string extension) => _enabledExtensions.Contains(extension)
        || (_webgl2 && extension is "OES_texture_float" or "OES_element_index_uint" or "OES_standard_derivatives" or "ANGLE_instanced_arrays");

    public void LoseContext()
    {
        if (_lost)
        {
            return;
        }

        _lost = true;
        _lostReported = false;
    }

    public void RestoreContext()
    {
        if (!_lost || _disposed)
        {
            return;
        }

        _makeCurrent();
        DestroyDrawingBuffer();
        _generation++;
        _lost = false;
        _error = Gl.NoError;
        Initialize();
    }

    public int GetError()
    {
        if (_lost)
        {
            if (_lostReported)
            {
                return Gl.NoError;
            }

            _lostReported = true;
            return Gl.ContextLostWebGl;
        }

        if (_error != Gl.NoError)
        {
            var error = _error;
            _error = Gl.NoError;
            return error;
        }

        _makeCurrent();
        return _gl.GetError();
    }

    /// <summary>Records a WebGL error (the first one until getError) and warns as Chrome does. Returns false for the checks.</summary>
    private bool Fail(int error, string function, string message)
    {
        if (_error == Gl.NoError)
        {
            _error = error;
        }

        if (_warnings < MaxConsoleWarnings)
        {
            _warnings++;
            Warning?.Invoke($"WebGL: {Gl.ErrorName(error)}: {function}: {message}");
            if (_warnings == MaxConsoleWarnings)
            {
                Warning?.Invoke("WebGL: too many errors, no more errors will be reported to the console for this context.");
            }
        }

        return false;
    }

    // The start of every call: a lost or disposed context does nothing; otherwise its GL context is made current.
    private bool Begin()
    {
        if (_lost || _disposed)
        {
            return false;
        }

        _makeCurrent();
        return true;
    }

    /// <summary>
    /// The WebGL object checks (WebGL 1.0, section 5.14): an object of another context, or of this context before it was
    /// lost, is INVALID_OPERATION, and so is one the script deleted.
    /// </summary>
    private bool Check<T>(IWebGlObject? value, string function, out T? obj, bool allowNull = true)
        where T : GlObject
    {
        obj = null;
        if (value is null)
        {
            return allowNull || Fail(Gl.InvalidValue, function, "no object");
        }

        if (value is not T typed || typed.Owner != this || typed.Generation != _generation)
        {
            return Fail(Gl.InvalidOperation, function, "object does not belong to this context");
        }

        if (typed.Deleted)
        {
            return Fail(Gl.InvalidOperation, function, "attempt to use a deleted object");
        }

        obj = typed;
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lost = true;
        _destroy();
    }
}
