namespace ManagedWebEngine.Gpu;

/// <summary>
/// One WebGL2RenderingContext (WebGL 2.0, #1221): the WebGL 1 calls of <see cref="IWebGlContext"/> with WebGL 2's rules
/// (sized internal formats, the buffer binding restrictions, any texture size with mipmaps) and the OpenGL ES 3.0 additions,
/// each checked by WebGL 2.0's validation (WebGL 2.0, sections 3 and 5) before it reaches the driver. In a WebGL 2 context
/// instancing, 32-bit indices and float textures are core: <see cref="IWebGlContext.DrawArraysInstanced"/>,
/// <see cref="IWebGlContext.DrawElementsInstanced"/> and <see cref="IWebGlContext.VertexAttribDivisor"/> need no extension.
/// Offsets and sizes are bytes; typed array arguments are the bytes of their range, with their kind where the type is checked.
/// </summary>
public interface IWebGl2Context : IWebGlContext
{
    // Buffers.
    void BindBufferBase(int target, int index, IWebGlObject? buffer);
    void BindBufferRange(int target, int index, IWebGlObject? buffer, long offset, long size);
    void CopyBufferSubData(int readTarget, int writeTarget, long readOffset, long writeOffset, long size);
    void GetBufferSubData(int target, long srcByteOffset, Span<byte> destination);
    object? GetIndexedParameter(int target, int index);

    // Vertex array objects.
    IWebGlObject? CreateVertexArray();
    void BindVertexArray(IWebGlObject? vertexArray);

    // Vertex attributes and drawing.
    void VertexAttribIPointer(int index, int size, int type, int stride, long offset);
    void VertexAttribI4i(int index, ReadOnlySpan<int> values);
    void VertexAttribI4ui(int index, ReadOnlySpan<uint> values);
    void DrawRangeElements(int mode, int start, int end, int count, int type, long offset);
    void DrawBuffers(ReadOnlySpan<int> buffers);
    void ClearBufferfv(int buffer, int drawbuffer, ReadOnlySpan<float> values);
    void ClearBufferiv(int buffer, int drawbuffer, ReadOnlySpan<int> values);
    void ClearBufferuiv(int buffer, int drawbuffer, ReadOnlySpan<uint> values);
    void ClearBufferfi(int buffer, int drawbuffer, float depth, int stencil);

    /// <summary>readPixels into the bound PIXEL_PACK_BUFFER at <paramref name="offset"/>.</summary>
    void ReadPixels(int x, int y, int width, int height, int format, int type, long offset);

    // Framebuffers and renderbuffers.
    void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, int mask, int filter);
    void FramebufferTextureLayer(int target, int attachment, IWebGlObject? texture, int level, int layer);
    void InvalidateFramebuffer(int target, ReadOnlySpan<int> attachments);
    void InvalidateSubFramebuffer(int target, ReadOnlySpan<int> attachments, int x, int y, int width, int height);
    void ReadBuffer(int source);
    object? GetInternalformatParameter(int target, int internalformat, int pname);
    void RenderbufferStorageMultisample(int target, int samples, int internalformat, int width, int height);

    // Textures.
    void TexStorage2D(int target, int levels, int internalformat, int width, int height);
    void TexStorage3D(int target, int levels, int internalformat, int width, int height, int depth);
    void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        ReadOnlySpan<byte> pixels, bool hasPixels, WebGlArrayType arrayType);
    void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format, int type,
        ReadOnlySpan<byte> pixels, WebGlArrayType arrayType);
    /// <summary>The uploads from the bound PIXEL_UNPACK_BUFFER, starting at <paramref name="offset"/> bytes into it.</summary>
    void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, long offset);
    void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, long offset);
    void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type, long offset);
    void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format, int type,
        long offset);

    /// <summary>
    /// The uploads from a DOM source (an img, a canvas, ImageData) with WebGL 2's explicit size: the rectangle starts at
    /// UNPACK_SKIP_PIXELS and UNPACK_SKIP_ROWS of the source; a 3D upload takes its images one below the other, each
    /// UNPACK_IMAGE_HEIGHT rows apart (WebGL 2.0, section 5.35). Every format of WebGL 2's TexImageSource table is taken.
    /// </summary>
    void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, WebGlPixels source);
    void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, WebGlPixels source);
    void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        WebGlPixels source);
    void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format, int type,
        WebGlPixels source);

    void CopyTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height);
    void CompressedTexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, ReadOnlySpan<byte> data);
    void CompressedTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format,
        ReadOnlySpan<byte> data);

    // Programs and uniforms.
    int GetFragDataLocation(IWebGlObject? program, string name);
    void Uniformui(IWebGlObject? location, int components, ReadOnlySpan<uint> values);

    /// <summary>uniformMatrix{columns}x{rows}fv, the square ones included.</summary>
    void UniformMatrix(IWebGlObject? location, int columns, int rows, bool transpose, ReadOnlySpan<float> values);

    // Uniform buffer objects.
    IReadOnlyList<int>? GetUniformIndices(IWebGlObject? program, IReadOnlyList<string> names);
    object? GetActiveUniforms(IWebGlObject? program, IReadOnlyList<int> indices, int pname);
    int GetUniformBlockIndex(IWebGlObject? program, string name);
    object? GetActiveUniformBlockParameter(IWebGlObject? program, int blockIndex, int pname);
    string? GetActiveUniformBlockName(IWebGlObject? program, int blockIndex);
    void UniformBlockBinding(IWebGlObject? program, int blockIndex, int binding);

    // Samplers.
    IWebGlObject? CreateSampler();
    void BindSampler(int unit, IWebGlObject? sampler);
    void SamplerParameteri(IWebGlObject? sampler, int pname, int param);
    void SamplerParameterf(IWebGlObject? sampler, int pname, float param);
    object? GetSamplerParameter(IWebGlObject? sampler, int pname);

    // Queries.
    IWebGlObject? CreateQuery();
    void BeginQuery(int target, IWebGlObject? query);
    void EndQuery(int target);
    IWebGlObject? GetQuery(int target, int pname);
    object? GetQueryParameter(IWebGlObject? query, int pname);

    // Sync objects.
    IWebGlObject? FenceSync(int condition, int flags);
    int ClientWaitSync(IWebGlObject? sync, int flags, long timeout);
    void WaitSync(IWebGlObject? sync, int flags, long timeout);
    object? GetSyncParameter(IWebGlObject? sync, int pname);

    // Transform feedback.
    IWebGlObject? CreateTransformFeedback();
    void BindTransformFeedback(int target, IWebGlObject? transformFeedback);
    void BeginTransformFeedback(int primitiveMode);
    void EndTransformFeedback();
    void PauseTransformFeedback();
    void ResumeTransformFeedback();
    void TransformFeedbackVaryings(IWebGlObject? program, IReadOnlyList<string> varyings, int bufferMode);
    WebGlActiveInfo? GetTransformFeedbackVarying(IWebGlObject? program, int index);
}
