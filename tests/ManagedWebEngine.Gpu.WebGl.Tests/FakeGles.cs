namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>
/// The fake GL of the validation layer's tests: names count up, every shader compiles and every program links with the
/// attributes and uniforms the test declares, and the calls that reach the driver are recorded. Nothing is rendered.
/// </summary>
internal sealed class FakeGles : Gles
{
    private uint _next = 1;

    /// <summary>The calls that reached the driver, by name.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The active attributes of every linked program: name to location.</summary>
    public Dictionary<string, int> Attributes { get; } = new() { ["position"] = 0 };

    /// <summary>The active uniforms of every linked program: name, type and array size; the location is the index.</summary>
    public List<(string Name, int Type, int Size)> Uniforms { get; } = [("color", 0x8B52, 1)];

    public override string Extensions => "GL_OES_element_index_uint GL_OES_packed_depth_stencil GL_OES_rgb8_rgba8 GL_OES_texture_float";

    /// <summary>The sizes of the texSubImage2D writes and whether all were zero.</summary>
    public List<int> TexSubImageSizes { get; } = [];

    public bool TexSubImageAllZero { get; private set; } = true;

    public override void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        ReadOnlySpan<byte> pixels)
    {
        TexSubImageSizes.Add(pixels.Length);
        TexSubImageAllZero &= !pixels.ContainsAnyExcept((byte)0);
    }

    public override uint GenBuffer() => _next++;

    public override uint GenFramebuffer() => _next++;

    public override uint GenRenderbuffer() => _next++;

    public override uint GenTexture() => _next++;

    public override uint CreateProgram() => _next++;

    public override uint CreateShader(int type) => _next++;

    public override void GetShaderiv(uint shader, int pname, Span<int> data) => data[0] = 1;

    public override void GetProgramiv(uint program, int pname, Span<int> data) => data[0] = pname switch
    {
        0x8B89 => Attributes.Count,
        0x8B86 => Uniforms.Count,
        0x8A36 => UniformBlockSizes.Count,
        0x8C83 => TransformFeedbackVaryingCount,
        0x8C7F => 0x8C8C,
        _ => 1,
    };

    /// <summary>WebGL 2: the data sizes of every linked program's uniform blocks (binding 0 each), and its captured varyings.</summary>
    public List<int> UniformBlockSizes { get; } = [];

    public int TransformFeedbackVaryingCount { get; set; }

    public override void GetActiveUniformBlockiv(uint program, uint index, int pname, Span<int> data) =>
        data[0] = pname == 0x8A40 ? UniformBlockSizes[(int)index] : 0;

    public override uint GenVertexArray() => _next++;

    public override uint GenSampler() => _next++;

    public override uint GenQuery() => _next++;

    public override uint GenTransformFeedback() => _next++;

    public override nint FenceSync(int condition, int flags) => (nint)_next++;

    public override void DrawArraysInstanced(int mode, int first, int count, int primcount) => Calls.Add("drawArraysInstanced");

    public override void TexImage2DFromBuffer(int target, int level, int internalformat, int width, int height, int format, int type,
        nint offset) => Calls.Add($"texImage2DFromBuffer:{offset}");

    /// <summary>What the driver says about every query's QUERY_RESULT_AVAILABLE, and the parameters asked for.</summary>
    public bool QueryAvailable { get; set; }

    public override uint GetQueryObjectui(uint query, int pname)
    {
        Calls.Add($"getQueryObject:{pname:X}");
        return pname == 0x8867 ? (QueryAvailable ? 1u : 0u) : 1u;
    }

    public override void ReadPixelsToBuffer(int x, int y, int width, int height, int format, int type, nint offset) =>
        Calls.Add($"readPixelsToBuffer:{offset}");

    public override void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format,
        int type, ReadOnlySpan<byte> pixels) => Calls.Add("texImage3D");

    public override void CopyBufferSubData(int readTarget, int writeTarget, nint readOffset, nint writeOffset, nint size) =>
        Calls.Add("copyBufferSubData");

    public override void GetIntegerv(int pname, Span<int> data) => data[0] = pname switch
    {
        0x8869 => 16,
        0x8B4D => 16,
        _ => 4096,
    };

    public override (int Size, int Type, string Name)? GetActiveAttrib(uint program, uint index) =>
        index < Attributes.Count ? (1, 0x8B52, Attributes.Keys.ElementAt((int)index)) : null;

    public override int GetAttribLocation(uint program, string name) => Attributes.TryGetValue(name, out var location) ? location : -1;

    public override (int Size, int Type, string Name)? GetActiveUniform(uint program, uint index) =>
        index < Uniforms.Count ? (Uniforms[(int)index].Size, Uniforms[(int)index].Type, Uniforms[(int)index].Name + (Uniforms[(int)index].Size > 1 ? "[0]" : "")) : null;

    public override int GetUniformLocation(uint program, string name)
    {
        var index = Uniforms.FindIndex(u => u.Name == name || name.StartsWith(u.Name + "[", StringComparison.Ordinal));
        return index < 0 ? -1 : index * 100 + (name.EndsWith(']') ? int.Parse(name[(name.IndexOf('[') + 1)..^1], System.Globalization.CultureInfo.InvariantCulture) : 0);
    }

    public override int CheckFramebufferStatus(int target) => 0x8CD5;

    public override void CompileShader(uint shader) => Calls.Add("compileShader");

    public override void DrawArrays(int mode, int first, int count) => Calls.Add("drawArrays");

    public override void DrawElements(int mode, int count, int type, nint offset) => Calls.Add("drawElements");

    public override void Clear(int mask) => Calls.Add($"clear:{mask}");

    /// <summary>The pixels of the last texImage2D that reached the driver.</summary>
    public byte[]? LastTexImage { get; private set; }

    /// <summary>The sizes of the bufferData calls and the bytes written by bufferSubData, with whether they were all zero.</summary>
    public List<long> BufferDataSizes { get; } = [];

    public long BufferSubDataBytes { get; private set; }

    public bool BufferSubDataAllZero { get; private set; } = true;

    public override void BufferData(int target, nint size, ReadOnlySpan<byte> data, int usage) => BufferDataSizes.Add(size);

    public override void BufferSubData(int target, nint offset, ReadOnlySpan<byte> data)
    {
        BufferSubDataBytes += data.Length;
        BufferSubDataAllZero &= !data.ContainsAnyExcept((byte)0);
    }

    public override void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border) =>
        Calls.Add($"copyTexImage2D:{x},{y},{width},{height}");

    public override void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height) =>
        Calls.Add($"copyTexSubImage2D:{xoffset},{yoffset},{x},{y},{width},{height}");

    public override void BindBuffer(int target, uint buffer) => Calls.Add("bindBuffer");

    public override void BindTexture(int target, uint texture) => Calls.Add("bindTexture");

    public override void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type,
        ReadOnlySpan<byte> pixels)
    {
        Calls.Add("texImage2D");
        LastTexImage = pixels.ToArray();
    }

    public override void Uniform4fv(int location, int count, ReadOnlySpan<float> value) => Calls.Add("uniform4fv");

    /// <summary>The byte readPixels fills its pixels with; 0 leaves them as they are.</summary>
    public byte PixelValue { get; set; }

    public override void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> data)
    {
        if (PixelValue != 0)
        {
            data.Fill(PixelValue);
        }
    }
}
