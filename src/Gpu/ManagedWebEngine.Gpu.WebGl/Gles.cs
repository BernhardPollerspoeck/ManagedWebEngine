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
}
