using ManagedWebEngine.Images;

namespace ManagedWebEngine.Gpu;

/// <summary>
/// The WebGL 1 backend (#1220): creates a context per canvas on the platform's OpenGL ES (Mesa through EGL on Linux, ANGLE
/// on Windows). A host without GL has no backend, and then <c>getContext('webgl')</c> returns null.
/// </summary>
public interface IWebGlBackend
{
    /// <summary>
    /// A new context with a drawing buffer of the given size (at least 1×1). Null when the platform cannot make one
    /// (no display, no config, the driver refused).
    /// </summary>
    IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes);

    /// <summary>
    /// A new WebGL 2 context (#1221) on an OpenGL ES 3.0 context. Null when the platform cannot make one (no GLES 3), and
    /// for a backend without WebGL 2; then <c>getContext('webgl2')</c> returns null.
    /// </summary>
    IWebGl2Context? CreateContext2(int width, int height, WebGlContextAttributes attributes) => null;
}

/// <summary>The WebGLContextAttributes the page asks for; a context reports the ones it got.</summary>
public sealed record WebGlContextAttributes
{
    public bool Alpha { get; init; } = true;

    public bool Depth { get; init; } = true;

    public bool Stencil { get; init; }

    public bool Antialias { get; init; } = true;

    public bool PremultipliedAlpha { get; init; } = true;

    public bool PreserveDrawingBuffer { get; init; }
}

/// <summary>The kinds of WebGL objects.</summary>
public enum WebGlObjectKind
{
    Buffer,
    Framebuffer,
    Program,
    Renderbuffer,
    Shader,
    Texture,
    UniformLocation,

    // WebGL 2 (#1221).
    VertexArrayObject,
    Sampler,
    Query,
    Sync,
    TransformFeedback,
}

/// <summary>
/// A WebGL object (WebGLBuffer, WebGLTexture, …, WebGLUniformLocation). It belongs to the context that created it: another
/// context, and the same context after a lost context, reject it with INVALID_OPERATION.
/// </summary>
public interface IWebGlObject
{
    WebGlObjectKind Kind { get; }
}

/// <summary>The kind of an ArrayBufferView argument (texImage2D, readPixels check it against the type).</summary>
public enum WebGlArrayType
{
    None,
    Int8,
    Uint8,
    Uint8Clamped,
    Int16,
    Uint16,
    Int32,
    Uint32,
    Float32,
    Float64,
    DataView,
}

/// <summary>WebGLActiveInfo.</summary>
public sealed record WebGlActiveInfo(int Size, int Type, string Name);

/// <summary>WebGLShaderPrecisionFormat.</summary>
public sealed record WebGlShaderPrecisionFormat(int RangeMin, int RangeMax, int Precision);

/// <summary>
/// Pixels for texImage2D and texSubImage2D from a DOM source (ImageData, an img, a canvas): RGBA8, rows top to bottom.
/// <paramref name="Premultiplied"/> says whether the colour is premultiplied by alpha (an img or canvas bitmap) or not
/// (ImageData); the context converts them by UNPACK_FLIP_Y_WEBGL, UNPACK_PREMULTIPLY_ALPHA_WEBGL and the format and type.
/// </summary>
public sealed record WebGlPixels(int Width, int Height, byte[] Rgba, bool Premultiplied);

/// <summary>
/// One WebGLRenderingContext (WebGL 1.0): the GL calls with WebGL's validation (WebGL 1.0, section 6) in front of the driver.
/// An invalid call records a GL error for <see cref="GetError"/> and warns through <see cref="Warning"/> in Chrome's
/// words; it never reaches the driver. Enum and integer parameters are GL's values. Engine thread only.
/// </summary>
public interface IWebGlContext : IDisposable
{
    /// <summary>The drawing buffer's size (drawingBufferWidth and drawingBufferHeight), at most the driver's limits.</summary>
    int Width { get; }

    int Height { get; }

    /// <summary>The attributes the context has (getContextAttributes).</summary>
    WebGlContextAttributes Attributes { get; }

    /// <summary>Console warnings, as Chrome words them ("WebGL: INVALID_ENUM: bindBuffer: invalid target").</summary>
    Action<string>? Warning { get; set; }

    /// <summary>True after <see cref="LoseContext"/> until <see cref="RestoreContext"/>, and for good after Dispose (the host
    /// disposes the oldest context when a page has too many).</summary>
    bool IsContextLost { get; }

    /// <summary>
    /// Raised on the engine thread when the context was lost from outside (#1222): the GPU process it lives in ended. The page
    /// gets webglcontextlost, and <see cref="RestoreContext"/> makes a new context (webglcontextrestored). A context in the
    /// engine's own process is never lost this way.
    /// </summary>
    event Action? Lost;

    /// <summary>
    /// The canvas's size: when it differs from the size last asked for, a new, cleared drawing buffer of that size, made
    /// smaller (keeping its aspect ratio) where the driver's limits ask for it (WebGL 1.0, section 2.2); <see cref="Width"/>
    /// and <see cref="Height"/> report the buffer's size. Returns true if the buffer was created anew.
    /// </summary>
    bool Resize(int width, int height);

    /// <summary>The drawing buffer's pixels (toDataURL, a canvas as an image source); null for a lost context.</summary>
    Bitmap? Snapshot();

    /// <summary>
    /// The drawing buffer's pixels for the frame. Without preserveDrawingBuffer the buffer is cleared before the next
    /// drawing call, as after a browser's compositing.
    /// </summary>
    Bitmap? Present();

    /// <summary>The extensions this context offers (getSupportedExtensions).</summary>
    IReadOnlyList<string> SupportedExtensions { get; }

    /// <summary>Enables an extension (getExtension); false if it is not supported.</summary>
    bool EnableExtension(string name);

    /// <summary>WEBGL_lose_context.loseContext: every call is a no-op until <see cref="RestoreContext"/>.</summary>
    void LoseContext();

    /// <summary>WEBGL_lose_context.restoreContext: a fresh context; every object of the old one is invalid.</summary>
    void RestoreContext();

    int GetError();

    /// <summary>getParameter: an int, float, bool, string, int[], float[], bool[], an <see cref="IWebGlObject"/> or null.</summary>
    object? GetParameter(int pname);

    // State.
    void ActiveTexture(int texture);
    void BlendColor(float red, float green, float blue, float alpha);
    void BlendEquation(int mode);
    void BlendEquationSeparate(int modeRgb, int modeAlpha);
    void BlendFunc(int sfactor, int dfactor);
    void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha);
    void ClearColor(float red, float green, float blue, float alpha);
    void ClearDepth(float depth);
    void ClearStencil(int s);
    void ColorMask(bool red, bool green, bool blue, bool alpha);
    void CullFace(int mode);
    void DepthFunc(int func);
    void DepthMask(bool flag);
    void DepthRange(float zNear, float zFar);
    void Disable(int cap);
    void Enable(int cap);
    bool IsEnabled(int cap);
    void FrontFace(int mode);
    void Hint(int target, int mode);
    void LineWidth(float width);
    void PixelStorei(int pname, int param);
    void PolygonOffset(float factor, float units);
    void SampleCoverage(float value, bool invert);
    void Scissor(int x, int y, int width, int height);
    void StencilFunc(int func, int reference, int mask);
    void StencilFuncSeparate(int face, int func, int reference, int mask);
    void StencilMask(int mask);
    void StencilMaskSeparate(int face, int mask);
    void StencilOp(int fail, int zfail, int zpass);
    void StencilOpSeparate(int face, int fail, int zfail, int zpass);
    void Viewport(int x, int y, int width, int height);
    void Flush();
    void Finish();

    // Drawing.
    void Clear(int mask);
    void DrawArrays(int mode, int first, int count);
    void DrawElements(int mode, int count, int type, long offset);
    void DrawArraysInstanced(int mode, int first, int count, int primcount);
    void DrawElementsInstanced(int mode, int count, int type, long offset, int primcount);
    void VertexAttribDivisor(int index, int divisor);
    void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> pixels, WebGlArrayType arrayType);

    // Objects.
    IWebGlObject? CreateBuffer();
    IWebGlObject? CreateFramebuffer();
    IWebGlObject? CreateProgram();
    IWebGlObject? CreateRenderbuffer();
    IWebGlObject? CreateShader(int type);
    IWebGlObject? CreateTexture();
    void Delete(IWebGlObject? obj);
    bool IsObject(IWebGlObject? obj);

    // Buffers.
    void BindBuffer(int target, IWebGlObject? buffer);
    void BufferData(int target, long size, int usage);
    void BufferData(int target, ReadOnlySpan<byte> data, int usage);
    void BufferSubData(int target, long offset, ReadOnlySpan<byte> data);
    object? GetBufferParameter(int target, int pname);

    // Framebuffers and renderbuffers.
    void BindFramebuffer(int target, IWebGlObject? framebuffer);
    int CheckFramebufferStatus(int target);
    void FramebufferRenderbuffer(int target, int attachment, int renderbufferTarget, IWebGlObject? renderbuffer);
    void FramebufferTexture2D(int target, int attachment, int textarget, IWebGlObject? texture, int level);
    object? GetFramebufferAttachmentParameter(int target, int attachment, int pname);
    void BindRenderbuffer(int target, IWebGlObject? renderbuffer);
    void RenderbufferStorage(int target, int internalformat, int width, int height);
    object? GetRenderbufferParameter(int target, int pname);

    // Textures.
    void BindTexture(int target, IWebGlObject? texture);
    void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type,
        ReadOnlySpan<byte> pixels, bool hasPixels, WebGlArrayType arrayType);
    void TexImage2D(int target, int level, int internalformat, int format, int type, WebGlPixels source);
    void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        ReadOnlySpan<byte> pixels, WebGlArrayType arrayType);
    void TexSubImage2D(int target, int level, int xoffset, int yoffset, int format, int type, WebGlPixels source);
    void CompressedTexImage2D(int target, int level, int internalformat, int width, int height, int border, ReadOnlySpan<byte> data);
    void CompressedTexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, ReadOnlySpan<byte> data);
    void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border);
    void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height);
    void GenerateMipmap(int target);
    void TexParameterf(int target, int pname, float param);
    void TexParameteri(int target, int pname, int param);
    object? GetTexParameter(int target, int pname);

    // Shaders and programs.
    void ShaderSource(IWebGlObject? shader, string source);
    void CompileShader(IWebGlObject? shader);
    object? GetShaderParameter(IWebGlObject? shader, int pname);
    string? GetShaderInfoLog(IWebGlObject? shader);
    string? GetShaderSource(IWebGlObject? shader);
    WebGlShaderPrecisionFormat? GetShaderPrecisionFormat(int shaderType, int precisionType);
    void AttachShader(IWebGlObject? program, IWebGlObject? shader);
    void DetachShader(IWebGlObject? program, IWebGlObject? shader);
    IReadOnlyList<IWebGlObject>? GetAttachedShaders(IWebGlObject? program);
    void BindAttribLocation(IWebGlObject? program, int index, string name);
    void LinkProgram(IWebGlObject? program);
    void ValidateProgram(IWebGlObject? program);
    void UseProgram(IWebGlObject? program);
    object? GetProgramParameter(IWebGlObject? program, int pname);
    string? GetProgramInfoLog(IWebGlObject? program);
    WebGlActiveInfo? GetActiveAttrib(IWebGlObject? program, int index);
    WebGlActiveInfo? GetActiveUniform(IWebGlObject? program, int index);
    int GetAttribLocation(IWebGlObject? program, string name);
    IWebGlObject? GetUniformLocation(IWebGlObject? program, string name);
    object? GetUniform(IWebGlObject? program, IWebGlObject? location);

    // Uniforms and attributes.
    void Uniformf(IWebGlObject? location, int components, ReadOnlySpan<float> values);
    void Uniformi(IWebGlObject? location, int components, ReadOnlySpan<int> values);
    void UniformMatrix(IWebGlObject? location, int dimension, bool transpose, ReadOnlySpan<float> values);
    void DisableVertexAttribArray(int index);
    void EnableVertexAttribArray(int index);
    void VertexAttribf(int index, ReadOnlySpan<float> values);
    void VertexAttribPointer(int index, int size, int type, bool normalized, int stride, long offset);
    object? GetVertexAttrib(int index, int pname);
    long GetVertexAttribOffset(int index, int pname);
}
