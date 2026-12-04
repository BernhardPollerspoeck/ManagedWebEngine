namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// The raw OpenGL ES 2.0 calls the WebGL layer makes (plus the instanced draws of ANGLE_instanced_arrays), without any
/// validation. <see cref="NativeGles"/> calls the driver; the unit tests' fake GL overrides what it needs, so every call
/// does nothing and returns zero by default. One object per GL context, called with that context current.
/// </summary>
internal abstract class Gles
{
    /// <summary>The space-separated extension string of the driver (GL_EXTENSIONS).</summary>
    public virtual string Extensions => "";

    /// <summary>True if the driver has instanced drawing (GLES 3, ANGLE_instanced_arrays or EXT_instanced_arrays).</summary>
    public virtual bool HasInstancing => false;

    public virtual void ShaderSource(uint shader, string source)
    {
    }

    public virtual string GetShaderInfoLog(uint shader) => "";

    public virtual string GetProgramInfoLog(uint program) => "";

    /// <summary>glGetActiveAttrib: null if the index is out of range.</summary>
    public virtual (int Size, int Type, string Name)? GetActiveAttrib(uint program, uint index) => null;

    /// <summary>glGetActiveUniform: null if the index is out of range.</summary>
    public virtual (int Size, int Type, string Name)? GetActiveUniform(uint program, uint index) => null;

    public virtual void ActiveTexture(int texture)
    {
    }

    public virtual void AttachShader(uint program, uint shader)
    {
    }

    public virtual void BindAttribLocation(uint program, uint index, string name)
    {
    }

    public virtual void BindBuffer(int target, uint buffer)
    {
    }

    public virtual void BindFramebuffer(int target, uint framebuffer)
    {
    }

    public virtual void BindRenderbuffer(int target, uint renderbuffer)
    {
    }

    public virtual void BindTexture(int target, uint texture)
    {
    }

    public virtual void BlendColor(float red, float green, float blue, float alpha)
    {
    }

    public virtual void BlendEquation(int mode)
    {
    }

    public virtual void BlendEquationSeparate(int modeRgb, int modeAlpha)
    {
    }

    public virtual void BlendFunc(int sfactor, int dfactor)
    {
    }

    public virtual void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha)
    {
    }

    public virtual void BufferData(int target, nint size, ReadOnlySpan<byte> data, int usage)
    {
    }

    public virtual void BufferSubData(int target, nint offset, ReadOnlySpan<byte> data)
    {
    }

    public virtual int CheckFramebufferStatus(int target) => 0;

    public virtual void Clear(int mask)
    {
    }

    public virtual void ClearColor(float red, float green, float blue, float alpha)
    {
    }

    public virtual void ClearDepthf(float depth)
    {
    }

    public virtual void ClearStencil(int s)
    {
    }

    public virtual void ColorMask(bool red, bool green, bool blue, bool alpha)
    {
    }

    public virtual void CompileShader(uint shader)
    {
    }

    public virtual void CompressedTexImage2D(int target, int level, int internalformat, int width, int height, int border, ReadOnlySpan<byte> data)
    {
    }

    public virtual void CompressedTexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, ReadOnlySpan<byte> data)
    {
    }

    public virtual void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border)
    {
    }

    public virtual void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
    }

    public virtual uint CreateProgram() => 0;

    public virtual uint CreateShader(int type) => 0;

    public virtual void CullFace(int mode)
    {
    }

    public virtual void DeleteBuffer(uint name)
    {
    }

    public virtual void DeleteFramebuffer(uint name)
    {
    }

    public virtual void DeleteProgram(uint program)
    {
    }

    public virtual void DeleteRenderbuffer(uint name)
    {
    }

    public virtual void DeleteShader(uint shader)
    {
    }

    public virtual void DeleteTexture(uint name)
    {
    }

    public virtual void DepthFunc(int func)
    {
    }

    public virtual void DepthMask(bool flag)
    {
    }

    public virtual void DepthRangef(float zNear, float zFar)
    {
    }

    public virtual void DetachShader(uint program, uint shader)
    {
    }

    public virtual void Disable(int cap)
    {
    }

    public virtual void DisableVertexAttribArray(uint index)
    {
    }

    public virtual void DrawArrays(int mode, int first, int count)
    {
    }

    public virtual void DrawElements(int mode, int count, int type, nint offset)
    {
    }

    public virtual void Enable(int cap)
    {
    }

    public virtual void EnableVertexAttribArray(uint index)
    {
    }

    public virtual void Finish()
    {
    }

    public virtual void Flush()
    {
    }

    public virtual void FramebufferRenderbuffer(int target, int attachment, int renderbuffertarget, uint renderbuffer)
    {
    }

    public virtual void FramebufferTexture2D(int target, int attachment, int textarget, uint texture, int level)
    {
    }

    public virtual void FrontFace(int mode)
    {
    }

    public virtual uint GenBuffer() => 0;

    public virtual uint GenFramebuffer() => 0;

    public virtual uint GenRenderbuffer() => 0;

    public virtual uint GenTexture() => 0;

    public virtual void GenerateMipmap(int target)
    {
    }

    public virtual int GetAttribLocation(uint program, string name) => 0;

    public virtual void GetBooleanv(int pname, Span<byte> data)
    {
    }

    public virtual int GetError() => 0;

    public virtual void GetFloatv(int pname, Span<float> data)
    {
    }

    public virtual void GetFramebufferAttachmentParameteriv(int target, int attachment, int pname, Span<int> data)
    {
    }

    public virtual void GetIntegerv(int pname, Span<int> data)
    {
    }

    public virtual void GetProgramiv(uint program, int pname, Span<int> data)
    {
    }

    public virtual void GetRenderbufferParameteriv(int target, int pname, Span<int> data)
    {
    }

    public virtual void GetShaderiv(uint shader, int pname, Span<int> data)
    {
    }

    public virtual void GetShaderPrecisionFormat(int shadertype, int precisiontype, Span<int> range, Span<int> precision)
    {
    }

    public virtual void GetTexParameteriv(int target, int pname, Span<int> data)
    {
    }

    public virtual void GetTexParameterfv(int target, int pname, Span<float> data)
    {
    }

    public virtual void GetUniformfv(uint program, int location, Span<float> data)
    {
    }

    public virtual void GetUniformiv(uint program, int location, Span<int> data)
    {
    }

    public virtual int GetUniformLocation(uint program, string name) => 0;

    public virtual void Hint(int target, int mode)
    {
    }

    public virtual bool IsEnabled(int cap) => false;

    public virtual void LineWidth(float width)
    {
    }

    public virtual void LinkProgram(uint program)
    {
    }

    public virtual void PixelStorei(int pname, int param)
    {
    }

    public virtual void PolygonOffset(float factor, float units)
    {
    }

    public virtual void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> data)
    {
    }

    public virtual void RenderbufferStorage(int target, int internalformat, int width, int height)
    {
    }

    public virtual void SampleCoverage(float value, bool invert)
    {
    }

    public virtual void Scissor(int x, int y, int width, int height)
    {
    }

    public virtual void StencilFunc(int func, int reference, uint mask)
    {
    }

    public virtual void StencilFuncSeparate(int face, int func, int reference, uint mask)
    {
    }

    public virtual void StencilMask(uint mask)
    {
    }

    public virtual void StencilMaskSeparate(int face, uint mask)
    {
    }

    public virtual void StencilOp(int fail, int zfail, int zpass)
    {
    }

    public virtual void StencilOpSeparate(int face, int fail, int zfail, int zpass)
    {
    }

    public virtual void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, ReadOnlySpan<byte> pixels)
    {
    }

    public virtual void TexParameterf(int target, int pname, float param)
    {
    }

    public virtual void TexParameteri(int target, int pname, int param)
    {
    }

    public virtual void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, ReadOnlySpan<byte> pixels)
    {
    }

    public virtual void Uniform1fv(int location, int count, ReadOnlySpan<float> value)
    {
    }

    public virtual void Uniform2fv(int location, int count, ReadOnlySpan<float> value)
    {
    }

    public virtual void Uniform3fv(int location, int count, ReadOnlySpan<float> value)
    {
    }

    public virtual void Uniform4fv(int location, int count, ReadOnlySpan<float> value)
    {
    }

    public virtual void Uniform1iv(int location, int count, ReadOnlySpan<int> value)
    {
    }

    public virtual void Uniform2iv(int location, int count, ReadOnlySpan<int> value)
    {
    }

    public virtual void Uniform3iv(int location, int count, ReadOnlySpan<int> value)
    {
    }

    public virtual void Uniform4iv(int location, int count, ReadOnlySpan<int> value)
    {
    }

    public virtual void UniformMatrix2fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
    }

    public virtual void UniformMatrix3fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
    }

    public virtual void UniformMatrix4fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
    }

    public virtual void UseProgram(uint program)
    {
    }

    public virtual void ValidateProgram(uint program)
    {
    }

    public virtual void VertexAttrib1fv(uint index, ReadOnlySpan<float> values)
    {
    }

    public virtual void VertexAttrib2fv(uint index, ReadOnlySpan<float> values)
    {
    }

    public virtual void VertexAttrib3fv(uint index, ReadOnlySpan<float> values)
    {
    }

    public virtual void VertexAttrib4fv(uint index, ReadOnlySpan<float> values)
    {
    }

    public virtual void VertexAttribPointer(uint index, int size, int type, bool normalized, int stride, nint offset)
    {
    }

    public virtual void Viewport(int x, int y, int width, int height)
    {
    }

    public virtual void DrawArraysInstanced(int mode, int first, int count, int primcount)
    {
    }

    public virtual void DrawElementsInstanced(int mode, int count, int type, nint offset, int primcount)
    {
    }

    public virtual void VertexAttribDivisor(uint index, uint divisor)
    {
    }

    // OpenGL ES 3.0 (WebGL 2, #1221): only a GLES 3 context has them; the WebGL 1 context never calls them.

    public virtual uint GenVertexArray() => 0;

    public virtual void DeleteVertexArray(uint name)
    {
    }

    public virtual void BindVertexArray(uint name)
    {
    }

    public virtual uint GenSampler() => 0;

    public virtual void DeleteSampler(uint name)
    {
    }

    public virtual void BindSampler(uint unit, uint sampler)
    {
    }

    public virtual void SamplerParameteri(uint sampler, int pname, int param)
    {
    }

    public virtual void SamplerParameterf(uint sampler, int pname, float param)
    {
    }

    public virtual int GetSamplerParameteri(uint sampler, int pname) => 0;

    public virtual float GetSamplerParameterf(uint sampler, int pname) => 0;

    public virtual uint GenQuery() => 0;

    public virtual void DeleteQuery(uint name)
    {
    }

    public virtual void BeginQuery(int target, uint query)
    {
    }

    public virtual void EndQuery(int target)
    {
    }

    public virtual uint GetQueryObjectui(uint query, int pname) => 0;

    public virtual nint FenceSync(int condition, int flags) => 0;

    public virtual void DeleteSync(nint sync)
    {
    }

    public virtual int ClientWaitSync(nint sync, int flags, ulong timeout) => Gl.AlreadySignaled;

    public virtual void WaitSync(nint sync, int flags, ulong timeout)
    {
    }

    public virtual int GetSynci(nint sync, int pname) => pname == Gl.SyncStatus ? Gl.Signaled : 0;

    public virtual uint GenTransformFeedback() => 0;

    public virtual void DeleteTransformFeedback(uint name)
    {
    }

    public virtual void BindTransformFeedback(int target, uint name)
    {
    }

    public virtual void BeginTransformFeedback(int primitiveMode)
    {
    }

    public virtual void EndTransformFeedback()
    {
    }

    public virtual void PauseTransformFeedback()
    {
    }

    public virtual void ResumeTransformFeedback()
    {
    }

    public virtual void TransformFeedbackVaryings(uint program, IReadOnlyList<string> varyings, int bufferMode)
    {
    }

    public virtual (int Size, int Type, string Name)? GetTransformFeedbackVarying(uint program, uint index) => null;

    public virtual void BindBufferBase(int target, uint index, uint buffer)
    {
    }

    public virtual void BindBufferRange(int target, uint index, uint buffer, nint offset, nint size)
    {
    }

    public virtual void CopyBufferSubData(int readTarget, int writeTarget, nint readOffset, nint writeOffset, nint size)
    {
    }

    /// <summary>The buffer's bytes (glMapBufferRange for reading, then unmapped).</summary>
    public virtual void GetBufferSubData(int target, nint offset, Span<byte> data)
    {
    }

    public virtual uint GetUniformBlockIndex(uint program, string name) => uint.MaxValue;

    public virtual void GetActiveUniformBlockiv(uint program, uint index, int pname, Span<int> data)
    {
    }

    public virtual string GetActiveUniformBlockName(uint program, uint index) => "";

    public virtual void UniformBlockBinding(uint program, uint index, uint binding)
    {
    }

    public virtual void GetUniformIndices(uint program, IReadOnlyList<string> names, Span<uint> indices) => indices.Fill(uint.MaxValue);

    public virtual void GetActiveUniformsiv(uint program, ReadOnlySpan<uint> indices, int pname, Span<int> data)
    {
    }

    public virtual int GetFragDataLocation(uint program, string name) => -1;

    public virtual void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        ReadOnlySpan<byte> pixels)
    {
    }

    public virtual void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth,
        int format, int type, ReadOnlySpan<byte> pixels)
    {
    }

    public virtual void TexStorage2D(int target, int levels, int internalformat, int width, int height)
    {
    }

    public virtual void TexStorage3D(int target, int levels, int internalformat, int width, int height, int depth)
    {
    }

    public virtual void CopyTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height)
    {
    }

    public virtual void FramebufferTextureLayer(int target, int attachment, uint texture, int level, int layer)
    {
    }

    public virtual void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, int mask, int filter)
    {
    }

    public virtual void InvalidateFramebuffer(int target, ReadOnlySpan<int> attachments)
    {
    }

    public virtual void InvalidateSubFramebuffer(int target, ReadOnlySpan<int> attachments, int x, int y, int width, int height)
    {
    }

    public virtual void ReadBuffer(int source)
    {
    }

    public virtual void DrawBuffers(ReadOnlySpan<int> buffers)
    {
    }

    public virtual void ClearBufferfv(int buffer, int drawbuffer, ReadOnlySpan<float> value)
    {
    }

    public virtual void ClearBufferiv(int buffer, int drawbuffer, ReadOnlySpan<int> value)
    {
    }

    public virtual void ClearBufferuiv(int buffer, int drawbuffer, ReadOnlySpan<uint> value)
    {
    }

    public virtual void ClearBufferfi(int buffer, int drawbuffer, float depth, int stencil)
    {
    }

    public virtual void RenderbufferStorageMultisample(int target, int samples, int internalformat, int width, int height)
    {
    }

    public virtual void GetInternalformativ(int target, int internalformat, int pname, Span<int> data)
    {
    }

    public virtual void Uniformuiv(int components, int location, int count, ReadOnlySpan<uint> value)
    {
    }

    /// <summary>glUniformMatrix{columns}x{rows}fv, including the square ones.</summary>
    public virtual void UniformMatrixfv(int columns, int rows, int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
    }

    public virtual void GetUniformuiv(uint program, int location, Span<uint> data)
    {
    }

    public virtual void VertexAttribIPointer(uint index, int size, int type, int stride, nint offset)
    {
    }

    public virtual void VertexAttribI4iv(uint index, ReadOnlySpan<int> values)
    {
    }

    public virtual void VertexAttribI4uiv(uint index, ReadOnlySpan<uint> values)
    {
    }

    public virtual void DrawRangeElements(int mode, uint start, uint end, int count, int type, nint offset)
    {
    }

    /// <summary>glTexImage2D, glTexSubImage2D, glTexImage3D and glTexSubImage3D from the bound PIXEL_UNPACK_BUFFER at the offset.</summary>
    public virtual void TexImage2DFromBuffer(int target, int level, int internalformat, int width, int height, int format, int type, nint offset)
    {
    }

    public virtual void TexSubImage2DFromBuffer(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        nint offset)
    {
    }

    public virtual void TexImage3DFromBuffer(int target, int level, int internalformat, int width, int height, int depth, int format, int type,
        nint offset)
    {
    }

    public virtual void TexSubImage3DFromBuffer(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth,
        int format, int type, nint offset)
    {
    }

    /// <summary>glReadPixels into the bound PIXEL_PACK_BUFFER at the offset.</summary>
    public virtual void ReadPixelsToBuffer(int x, int y, int width, int height, int format, int type, nint offset)
    {
    }
}
