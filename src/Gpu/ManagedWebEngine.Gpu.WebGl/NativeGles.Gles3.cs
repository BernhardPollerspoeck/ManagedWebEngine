using System.Runtime.InteropServices;
using System.Text;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// The OpenGL ES 3.0 entry points of WebGL 2 (#1221). They are resolved for every context but only a GLES 3 context (the
/// WebGL 2 one) calls them; one the driver lacks stays zero and its call throws, so WebGL 2 needs a driver with all of them.
/// </summary>
internal sealed unsafe partial class NativeGles
{
    private delegate* unmanaged<int, uint*, void> _GenVertexArrays, _DeleteVertexArrays, _GenSamplers, _DeleteSamplers, _GenQueries,
        _DeleteQueries, _GenTransformFeedbacks, _DeleteTransformFeedbacks;
    private delegate* unmanaged<uint, void> _BindVertexArray;
    private delegate* unmanaged<uint, uint, void> _BindSampler;
    private delegate* unmanaged<uint, int, int, void> _SamplerParameteri;
    private delegate* unmanaged<uint, int, float, void> _SamplerParameterf;
    private delegate* unmanaged<uint, int, int*, void> _GetSamplerParameteriv;
    private delegate* unmanaged<uint, int, float*, void> _GetSamplerParameterfv;
    private delegate* unmanaged<int, uint, void> _BeginQuery, _BindTransformFeedback;
    private delegate* unmanaged<int, void> _EndQuery, _BeginTransformFeedback, _ReadBuffer;
    private delegate* unmanaged<uint, int, uint*, void> _GetQueryObjectuiv;
    private delegate* unmanaged<int, int, nint> _FenceSync;
    private delegate* unmanaged<nint, void> _DeleteSync;
    private delegate* unmanaged<nint, int, ulong, int> _ClientWaitSync;
    private delegate* unmanaged<nint, int, ulong, void> _WaitSync;
    private delegate* unmanaged<nint, int, int, int*, int*, void> _GetSynciv;
    private delegate* unmanaged<void> _EndTransformFeedback, _PauseTransformFeedback, _ResumeTransformFeedback;
    private delegate* unmanaged<uint, int, byte**, int, void> _TransformFeedbackVaryings;
    private delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void> _GetTransformFeedbackVarying;
    private delegate* unmanaged<int, uint, uint, void> _BindBufferBase;
    private delegate* unmanaged<int, uint, uint, nint, nint, void> _BindBufferRange;
    private delegate* unmanaged<int, int, nint, nint, nint, void> _CopyBufferSubData;
    private delegate* unmanaged<int, nint, nint, int, void*> _MapBufferRange;
    private delegate* unmanaged<int, byte> _UnmapBuffer;
    private delegate* unmanaged<uint, byte*, uint> _GetUniformBlockIndex;
    private delegate* unmanaged<uint, uint, int, int*, void> _GetActiveUniformBlockiv;
    private delegate* unmanaged<uint, uint, int, int*, byte*, void> _GetActiveUniformBlockName;
    private delegate* unmanaged<uint, uint, uint, void> _UniformBlockBinding;
    private delegate* unmanaged<uint, int, byte**, uint*, void> _GetUniformIndices;
    private delegate* unmanaged<uint, int, uint*, int, int*, void> _GetActiveUniformsiv;
    private delegate* unmanaged<uint, byte*, int> _GetFragDataLocation;
    private delegate* unmanaged<int, int, int, int, int, int, int, int, int, void*, void> _TexImage3D;
    private delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void*, void> _TexSubImage3D;
    private delegate* unmanaged<int, int, int, int, int, void> _TexStorage2D;
    private delegate* unmanaged<int, int, int, int, int, int, void> _TexStorage3D;
    private delegate* unmanaged<int, int, int, int, int, int, int, int, int, void> _CopyTexSubImage3D;
    private delegate* unmanaged<int, int, uint, int, int, void> _FramebufferTextureLayer;
    private delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void> _BlitFramebuffer;
    private delegate* unmanaged<int, int, int*, void> _InvalidateFramebuffer;
    private delegate* unmanaged<int, int, int*, int, int, int, int, void> _InvalidateSubFramebuffer;
    private delegate* unmanaged<int, int*, void> _DrawBuffers;
    private delegate* unmanaged<int, int, float*, void> _ClearBufferfv;
    private delegate* unmanaged<int, int, int*, void> _ClearBufferiv;
    private delegate* unmanaged<int, int, uint*, void> _ClearBufferuiv;
    private delegate* unmanaged<int, int, float, int, void> _ClearBufferfi;
    private delegate* unmanaged<int, int, int, int, int, void> _RenderbufferStorageMultisample;
    private delegate* unmanaged<int, int, int, int, int*, void> _GetInternalformativ;
    private delegate* unmanaged<int, int, uint*, void> _Uniform1uiv, _Uniform2uiv, _Uniform3uiv, _Uniform4uiv;
    private delegate* unmanaged<int, int, byte, float*, void> _UniformMatrix2x3fv, _UniformMatrix3x2fv, _UniformMatrix2x4fv,
        _UniformMatrix4x2fv, _UniformMatrix3x4fv, _UniformMatrix4x3fv;
    private delegate* unmanaged<uint, int, uint*, void> _GetUniformuiv;
    private delegate* unmanaged<uint, int, int, int, nint, void> _VertexAttribIPointer;
    private delegate* unmanaged<uint, int*, void> _VertexAttribI4iv;
    private delegate* unmanaged<uint, uint*, void> _VertexAttribI4uiv;
    private delegate* unmanaged<int, uint, uint, int, int, nint, void> _DrawRangeElements;
    private delegate* unmanaged<int, int, int, int, int, int, nint, void> _ReadPixelsOffset;

    private void LoadGles3(Func<string, nint> load)
    {
        _GenVertexArrays = (delegate* unmanaged<int, uint*, void>)load("glGenVertexArrays");
        _DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)load("glDeleteVertexArrays");
        _BindVertexArray = (delegate* unmanaged<uint, void>)load("glBindVertexArray");
        _GenSamplers = (delegate* unmanaged<int, uint*, void>)load("glGenSamplers");
        _DeleteSamplers = (delegate* unmanaged<int, uint*, void>)load("glDeleteSamplers");
        _BindSampler = (delegate* unmanaged<uint, uint, void>)load("glBindSampler");
        _SamplerParameteri = (delegate* unmanaged<uint, int, int, void>)load("glSamplerParameteri");
        _SamplerParameterf = (delegate* unmanaged<uint, int, float, void>)load("glSamplerParameterf");
        _GetSamplerParameteriv = (delegate* unmanaged<uint, int, int*, void>)load("glGetSamplerParameteriv");
        _GetSamplerParameterfv = (delegate* unmanaged<uint, int, float*, void>)load("glGetSamplerParameterfv");
        _GenQueries = (delegate* unmanaged<int, uint*, void>)load("glGenQueries");
        _DeleteQueries = (delegate* unmanaged<int, uint*, void>)load("glDeleteQueries");
        _BeginQuery = (delegate* unmanaged<int, uint, void>)load("glBeginQuery");
        _EndQuery = (delegate* unmanaged<int, void>)load("glEndQuery");
        _GetQueryObjectuiv = (delegate* unmanaged<uint, int, uint*, void>)load("glGetQueryObjectuiv");
        _FenceSync = (delegate* unmanaged<int, int, nint>)load("glFenceSync");
        _DeleteSync = (delegate* unmanaged<nint, void>)load("glDeleteSync");
        _ClientWaitSync = (delegate* unmanaged<nint, int, ulong, int>)load("glClientWaitSync");
        _WaitSync = (delegate* unmanaged<nint, int, ulong, void>)load("glWaitSync");
        _GetSynciv = (delegate* unmanaged<nint, int, int, int*, int*, void>)load("glGetSynciv");
        _GenTransformFeedbacks = (delegate* unmanaged<int, uint*, void>)load("glGenTransformFeedbacks");
        _DeleteTransformFeedbacks = (delegate* unmanaged<int, uint*, void>)load("glDeleteTransformFeedbacks");
        _BindTransformFeedback = (delegate* unmanaged<int, uint, void>)load("glBindTransformFeedback");
        _BeginTransformFeedback = (delegate* unmanaged<int, void>)load("glBeginTransformFeedback");
        _EndTransformFeedback = (delegate* unmanaged<void>)load("glEndTransformFeedback");
        _PauseTransformFeedback = (delegate* unmanaged<void>)load("glPauseTransformFeedback");
        _ResumeTransformFeedback = (delegate* unmanaged<void>)load("glResumeTransformFeedback");
        _TransformFeedbackVaryings = (delegate* unmanaged<uint, int, byte**, int, void>)load("glTransformFeedbackVaryings");
        _GetTransformFeedbackVarying = (delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void>)load("glGetTransformFeedbackVarying");
        _BindBufferBase = (delegate* unmanaged<int, uint, uint, void>)load("glBindBufferBase");
        _BindBufferRange = (delegate* unmanaged<int, uint, uint, nint, nint, void>)load("glBindBufferRange");
        _CopyBufferSubData = (delegate* unmanaged<int, int, nint, nint, nint, void>)load("glCopyBufferSubData");
        _MapBufferRange = (delegate* unmanaged<int, nint, nint, int, void*>)load("glMapBufferRange");
        _UnmapBuffer = (delegate* unmanaged<int, byte>)load("glUnmapBuffer");
        _GetUniformBlockIndex = (delegate* unmanaged<uint, byte*, uint>)load("glGetUniformBlockIndex");
        _GetActiveUniformBlockiv = (delegate* unmanaged<uint, uint, int, int*, void>)load("glGetActiveUniformBlockiv");
        _GetActiveUniformBlockName = (delegate* unmanaged<uint, uint, int, int*, byte*, void>)load("glGetActiveUniformBlockName");
        _UniformBlockBinding = (delegate* unmanaged<uint, uint, uint, void>)load("glUniformBlockBinding");
        _GetUniformIndices = (delegate* unmanaged<uint, int, byte**, uint*, void>)load("glGetUniformIndices");
        _GetActiveUniformsiv = (delegate* unmanaged<uint, int, uint*, int, int*, void>)load("glGetActiveUniformsiv");
        _GetFragDataLocation = (delegate* unmanaged<uint, byte*, int>)load("glGetFragDataLocation");
        _TexImage3D = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, void*, void>)load("glTexImage3D");
        _TexSubImage3D = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void*, void>)load("glTexSubImage3D");
        _TexStorage2D = (delegate* unmanaged<int, int, int, int, int, void>)load("glTexStorage2D");
        _TexStorage3D = (delegate* unmanaged<int, int, int, int, int, int, void>)load("glTexStorage3D");
        _CopyTexSubImage3D = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, void>)load("glCopyTexSubImage3D");
        _FramebufferTextureLayer = (delegate* unmanaged<int, int, uint, int, int, void>)load("glFramebufferTextureLayer");
        _BlitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void>)load("glBlitFramebuffer");
        _InvalidateFramebuffer = (delegate* unmanaged<int, int, int*, void>)load("glInvalidateFramebuffer");
        _InvalidateSubFramebuffer = (delegate* unmanaged<int, int, int*, int, int, int, int, void>)load("glInvalidateSubFramebuffer");
        _ReadBuffer = (delegate* unmanaged<int, void>)load("glReadBuffer");
        _DrawBuffers = (delegate* unmanaged<int, int*, void>)load("glDrawBuffers");
        _ClearBufferfv = (delegate* unmanaged<int, int, float*, void>)load("glClearBufferfv");
        _ClearBufferiv = (delegate* unmanaged<int, int, int*, void>)load("glClearBufferiv");
        _ClearBufferuiv = (delegate* unmanaged<int, int, uint*, void>)load("glClearBufferuiv");
        _ClearBufferfi = (delegate* unmanaged<int, int, float, int, void>)load("glClearBufferfi");
        _RenderbufferStorageMultisample = (delegate* unmanaged<int, int, int, int, int, void>)load("glRenderbufferStorageMultisample");
        _GetInternalformativ = (delegate* unmanaged<int, int, int, int, int*, void>)load("glGetInternalformativ");
        _Uniform1uiv = (delegate* unmanaged<int, int, uint*, void>)load("glUniform1uiv");
        _Uniform2uiv = (delegate* unmanaged<int, int, uint*, void>)load("glUniform2uiv");
        _Uniform3uiv = (delegate* unmanaged<int, int, uint*, void>)load("glUniform3uiv");
        _Uniform4uiv = (delegate* unmanaged<int, int, uint*, void>)load("glUniform4uiv");
        _UniformMatrix2x3fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix2x3fv");
        _UniformMatrix3x2fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix3x2fv");
        _UniformMatrix2x4fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix2x4fv");
        _UniformMatrix4x2fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix4x2fv");
        _UniformMatrix3x4fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix3x4fv");
        _UniformMatrix4x3fv = (delegate* unmanaged<int, int, byte, float*, void>)load("glUniformMatrix4x3fv");
        _GetUniformuiv = (delegate* unmanaged<uint, int, uint*, void>)load("glGetUniformuiv");
        _VertexAttribIPointer = (delegate* unmanaged<uint, int, int, int, nint, void>)load("glVertexAttribIPointer");
        _VertexAttribI4iv = (delegate* unmanaged<uint, int*, void>)load("glVertexAttribI4iv");
        _VertexAttribI4uiv = (delegate* unmanaged<uint, uint*, void>)load("glVertexAttribI4uiv");
        _DrawRangeElements = (delegate* unmanaged<int, uint, uint, int, int, nint, void>)load("glDrawRangeElements");
        _ReadPixelsOffset = (delegate* unmanaged<int, int, int, int, int, int, nint, void>)load("glReadPixels");
    }

    /// <summary>True when the driver has every GLES 3.0 entry point WebGL 2 calls.</summary>
    public bool HasGles3 => _GenVertexArrays != null && _BindVertexArray != null && _GenSamplers != null && _GenQueries != null
        && _FenceSync != null && _GenTransformFeedbacks != null && _BindBufferBase != null && _CopyBufferSubData != null
        && _MapBufferRange != null && _TexImage3D != null && _TexStorage2D != null && _BlitFramebuffer != null && _DrawBuffers != null
        && _ClearBufferfv != null && _VertexAttribIPointer != null && _DrawRangeElements != null && _GetUniformBlockIndex != null
        && _TransformFeedbackVaryings != null && _UniformMatrix2x3fv != null && _Uniform1uiv != null && _InvalidateFramebuffer != null;

    private static uint Gen(delegate* unmanaged<int, uint*, void> gen)
    {
        uint name;
        gen(1, &name);
        return name;
    }

    private static void Delete(delegate* unmanaged<int, uint*, void> delete, uint name) => delete(1, &name);

    public override uint GenVertexArray() => Gen(_GenVertexArrays);

    public override void DeleteVertexArray(uint name) => Delete(_DeleteVertexArrays, name);

    public override void BindVertexArray(uint name) => _BindVertexArray(name);

    public override uint GenSampler() => Gen(_GenSamplers);

    public override void DeleteSampler(uint name) => Delete(_DeleteSamplers, name);

    public override void BindSampler(uint unit, uint sampler) => _BindSampler(unit, sampler);

    public override void SamplerParameteri(uint sampler, int pname, int param) => _SamplerParameteri(sampler, pname, param);

    public override void SamplerParameterf(uint sampler, int pname, float param) => _SamplerParameterf(sampler, pname, param);

    public override int GetSamplerParameteri(uint sampler, int pname)
    {
        int value = 0;
        _GetSamplerParameteriv(sampler, pname, &value);
        return value;
    }

    public override float GetSamplerParameterf(uint sampler, int pname)
    {
        float value = 0;
        _GetSamplerParameterfv(sampler, pname, &value);
        return value;
    }

    public override uint GenQuery() => Gen(_GenQueries);

    public override void DeleteQuery(uint name) => Delete(_DeleteQueries, name);

    public override void BeginQuery(int target, uint query) => _BeginQuery(target, query);

    public override void EndQuery(int target) => _EndQuery(target);

    public override uint GetQueryObjectui(uint query, int pname)
    {
        uint value = 0;
        _GetQueryObjectuiv(query, pname, &value);
        return value;
    }

    public override nint FenceSync(int condition, int flags) => _FenceSync(condition, flags);

    public override void DeleteSync(nint sync) => _DeleteSync(sync);

    public override int ClientWaitSync(nint sync, int flags, ulong timeout) => _ClientWaitSync(sync, flags, timeout);

    public override void WaitSync(nint sync, int flags, ulong timeout) => _WaitSync(sync, flags, timeout);

    public override int GetSynci(nint sync, int pname)
    {
        int length = 0, value = 0;
        _GetSynciv(sync, pname, 1, &length, &value);
        return value;
    }

    public override uint GenTransformFeedback() => Gen(_GenTransformFeedbacks);

    public override void DeleteTransformFeedback(uint name) => Delete(_DeleteTransformFeedbacks, name);

    public override void BindTransformFeedback(int target, uint name) => _BindTransformFeedback(target, name);

    public override void BeginTransformFeedback(int primitiveMode) => _BeginTransformFeedback(primitiveMode);

    public override void EndTransformFeedback() => _EndTransformFeedback();

    public override void PauseTransformFeedback() => _PauseTransformFeedback();

    public override void ResumeTransformFeedback() => _ResumeTransformFeedback();

    public override void TransformFeedbackVaryings(uint program, IReadOnlyList<string> varyings, int bufferMode) =>
        WithStrings(varyings, texts => _TransformFeedbackVaryings(program, varyings.Count, (byte**)texts, bufferMode));

    public override (int Size, int Type, string Name)? GetTransformFeedbackVarying(uint program, uint index) =>
        ActiveInfo(program, index, 0x8C76, _GetTransformFeedbackVarying);

    public override void BindBufferBase(int target, uint index, uint buffer) => _BindBufferBase(target, index, buffer);

    public override void BindBufferRange(int target, uint index, uint buffer, nint offset, nint size) =>
        _BindBufferRange(target, index, buffer, offset, size);

    public override void CopyBufferSubData(int readTarget, int writeTarget, nint readOffset, nint writeOffset, nint size) =>
        _CopyBufferSubData(readTarget, writeTarget, readOffset, writeOffset, size);

    public override void GetBufferSubData(int target, nint offset, Span<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var mapped = _MapBufferRange(target, offset, data.Length, Gl.MapReadBit);
        if (mapped == null)
        {
            return;
        }

        new ReadOnlySpan<byte>(mapped, data.Length).CopyTo(data);
        _UnmapBuffer(target);
    }

    public override uint GetUniformBlockIndex(uint program, string name) =>
        WithString(name, text => _GetUniformBlockIndex(program, (byte*)text));

    public override void GetActiveUniformBlockiv(uint program, uint index, int pname, Span<int> data)
    {
        fixed (int* values = data)
        {
            _GetActiveUniformBlockiv(program, index, pname, values);
        }
    }

    public override string GetActiveUniformBlockName(uint program, uint index)
    {
        int length = 0;
        _GetActiveUniformBlockiv(program, index, 0x8A41, &length);
        return ReadString(length, (size, written, buffer) => _GetActiveUniformBlockName(program, index, size, written, buffer));
    }

    public override void UniformBlockBinding(uint program, uint index, uint binding) => _UniformBlockBinding(program, index, binding);

    public override void GetUniformIndices(uint program, IReadOnlyList<string> names, Span<uint> indices)
    {
        var result = new uint[names.Count];
        WithStrings(names, texts =>
        {
            fixed (uint* target = result)
            {
                _GetUniformIndices(program, names.Count, (byte**)texts, target);
            }
        });
        result.CopyTo(indices);
    }

    public override void GetActiveUniformsiv(uint program, ReadOnlySpan<uint> indices, int pname, Span<int> data)
    {
        fixed (uint* list = indices)
        fixed (int* values = data)
        {
            _GetActiveUniformsiv(program, indices.Length, list, pname, values);
        }
    }

    public override int GetFragDataLocation(uint program, string name) => WithString(name, text => _GetFragDataLocation(program, (byte*)text));

    public override void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format,
        int type, ReadOnlySpan<byte> pixels)
    {
        fixed (byte* data = pixels)
        {
            _TexImage3D(target, level, internalformat, width, height, depth, border, format, type, pixels.IsEmpty ? null : data);
        }
    }

    public override void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth,
        int format, int type, ReadOnlySpan<byte> pixels)
    {
        fixed (byte* data = pixels)
        {
            _TexSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, data);
        }
    }

    public override void TexStorage2D(int target, int levels, int internalformat, int width, int height) =>
        _TexStorage2D(target, levels, internalformat, width, height);

    public override void TexStorage3D(int target, int levels, int internalformat, int width, int height, int depth) =>
        _TexStorage3D(target, levels, internalformat, width, height, depth);

    public override void CopyTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height) =>
        _CopyTexSubImage3D(target, level, xoffset, yoffset, zoffset, x, y, width, height);

    public override void FramebufferTextureLayer(int target, int attachment, uint texture, int level, int layer) =>
        _FramebufferTextureLayer(target, attachment, texture, level, layer);

    public override void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, int mask,
        int filter) => _BlitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, mask, filter);

    public override void InvalidateFramebuffer(int target, ReadOnlySpan<int> attachments)
    {
        fixed (int* list = attachments)
        {
            _InvalidateFramebuffer(target, attachments.Length, list);
        }
    }

    public override void InvalidateSubFramebuffer(int target, ReadOnlySpan<int> attachments, int x, int y, int width, int height)
    {
        fixed (int* list = attachments)
        {
            _InvalidateSubFramebuffer(target, attachments.Length, list, x, y, width, height);
        }
    }

    public override void ReadBuffer(int source) => _ReadBuffer(source);

    public override void DrawBuffers(ReadOnlySpan<int> buffers)
    {
        fixed (int* list = buffers)
        {
            _DrawBuffers(buffers.Length, list);
        }
    }

    public override void ClearBufferfv(int buffer, int drawbuffer, ReadOnlySpan<float> value)
    {
        fixed (float* values = value)
        {
            _ClearBufferfv(buffer, drawbuffer, values);
        }
    }

    public override void ClearBufferiv(int buffer, int drawbuffer, ReadOnlySpan<int> value)
    {
        fixed (int* values = value)
        {
            _ClearBufferiv(buffer, drawbuffer, values);
        }
    }

    public override void ClearBufferuiv(int buffer, int drawbuffer, ReadOnlySpan<uint> value)
    {
        fixed (uint* values = value)
        {
            _ClearBufferuiv(buffer, drawbuffer, values);
        }
    }

    public override void ClearBufferfi(int buffer, int drawbuffer, float depth, int stencil) => _ClearBufferfi(buffer, drawbuffer, depth, stencil);

    public override void RenderbufferStorageMultisample(int target, int samples, int internalformat, int width, int height) =>
        _RenderbufferStorageMultisample(target, samples, internalformat, width, height);

    public override void GetInternalformativ(int target, int internalformat, int pname, Span<int> data)
    {
        fixed (int* values = data)
        {
            _GetInternalformativ(target, internalformat, pname, data.Length, values);
        }
    }

    public override void Uniformuiv(int components, int location, int count, ReadOnlySpan<uint> value)
    {
        fixed (uint* values = value)
        {
            var call = components switch { 1 => _Uniform1uiv, 2 => _Uniform2uiv, 3 => _Uniform3uiv, _ => _Uniform4uiv };
            call(location, count, values);
        }
    }

    public override void UniformMatrixfv(int columns, int rows, int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
        if (columns == rows)
        {
            switch (columns)
            {
                case 2:
                    UniformMatrix2fv(location, count, transpose, value);
                    return;
                case 3:
                    UniformMatrix3fv(location, count, transpose, value);
                    return;
                default:
                    UniformMatrix4fv(location, count, transpose, value);
                    return;
            }
        }

        var call = (columns, rows) switch
        {
            (2, 3) => _UniformMatrix2x3fv,
            (3, 2) => _UniformMatrix3x2fv,
            (2, 4) => _UniformMatrix2x4fv,
            (4, 2) => _UniformMatrix4x2fv,
            (3, 4) => _UniformMatrix3x4fv,
            _ => _UniformMatrix4x3fv,
        };
        fixed (float* values = value)
        {
            call(location, count, (byte)(transpose ? 1 : 0), values);
        }
    }

    public override void GetUniformuiv(uint program, int location, Span<uint> data)
    {
        fixed (uint* values = data)
        {
            _GetUniformuiv(program, location, values);
        }
    }

    public override void VertexAttribIPointer(uint index, int size, int type, int stride, nint offset) =>
        _VertexAttribIPointer(index, size, type, stride, offset);

    public override void VertexAttribI4iv(uint index, ReadOnlySpan<int> values)
    {
        fixed (int* v = values)
        {
            _VertexAttribI4iv(index, v);
        }
    }

    public override void VertexAttribI4uiv(uint index, ReadOnlySpan<uint> values)
    {
        fixed (uint* v = values)
        {
            _VertexAttribI4uiv(index, v);
        }
    }

    public override void DrawRangeElements(int mode, uint start, uint end, int count, int type, nint offset) =>
        _DrawRangeElements(mode, start, end, count, type, offset);

    public override void TexImage2DFromBuffer(int target, int level, int internalformat, int width, int height, int format, int type,
        nint offset) => _TexImage2D(target, level, internalformat, width, height, 0, format, type, (void*)offset);

    public override void TexSubImage2DFromBuffer(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        nint offset) => _TexSubImage2D(target, level, xoffset, yoffset, width, height, format, type, (void*)offset);

    public override void TexImage3DFromBuffer(int target, int level, int internalformat, int width, int height, int depth, int format,
        int type, nint offset) => _TexImage3D(target, level, internalformat, width, height, depth, 0, format, type, (void*)offset);

    public override void TexSubImage3DFromBuffer(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height,
        int depth, int format, int type, nint offset) =>
        _TexSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, (void*)offset);

    public override void ReadPixelsToBuffer(int x, int y, int width, int height, int format, int type, nint offset) =>
        _ReadPixelsOffset(x, y, width, height, format, type, offset);

    private static T WithString<T>(string value, Func<nint, T> call)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* text = bytes)
        {
            return call((nint)text);
        }
    }

    // The strings as a NUL-terminated UTF-8 array of pointers for the duration of the call.
    private static void WithStrings(IReadOnlyList<string> values, Action<nint> call)
    {
        var handles = values.Select(v => GCHandle.Alloc(Encoding.UTF8.GetBytes(v + "\0"), GCHandleType.Pinned)).ToArray();
        try
        {
            var pointers = handles.Select(h => h.AddrOfPinnedObject()).ToArray();
            fixed (nint* list = pointers)
            {
                call((nint)list);
            }
        }
        finally
        {
            foreach (var handle in handles)
            {
                handle.Free();
            }
        }
    }
}
