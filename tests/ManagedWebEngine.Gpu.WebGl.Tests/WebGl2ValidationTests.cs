namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>WebGL 2.0's additions to the validation layer (#1221) against the fake GL: invalid calls never reach the driver.</summary>
public sealed class WebGl2ValidationTests
{
    private const int ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, CopyReadBuffer = 0x8F36, CopyWriteBuffer = 0x8F37,
        UniformBuffer = 0x8A11, TransformFeedbackBuffer = 0x8C8E, PixelPackBuffer = 0x88EB, StaticDraw = 0x88E4, StreamRead = 0x88E1,
        Float = 0x1406, UnsignedByte = 0x1401, UnsignedShort = 0x1403, Triangles = 4, Points = 0, InvalidEnum = 0x0500, InvalidValue = 0x0501,
        InvalidOperation = 0x0502, Texture2D = 0x0DE1, Texture3D = 0x806F, Rgba = 0x1908, Red = 0x1903, R8 = 0x8229, Rgba8 = 0x8058,
        Rgba32F = 0x8814, VertexShader = 0x8B31, FragmentShader = 0x8B30, CompileStatus = 0x8B81, AnySamplesPassed = 0x8C2F,
        TransformFeedbackPrimitivesWritten = 0x8C88, SyncGpuCommandsComplete = 0x9117, UnpackFlipY = 0x9240;

    private readonly FakeGles _gl = new();

    private WebGlContext NewContext()
    {
        var context = new WebGlContext(_gl, 16, 16, new WebGlContextAttributes(), () => { }, () => { }, webgl2: true);
        _gl.Calls.Clear();
        return context;
    }

    // A linked program in use, with "position" (location 0) enabled on a buffer of three vec2 vertices.
    private static (IWebGlObject Program, IWebGlObject Buffer) ProgramWithTriangle(WebGlContext gl)
    {
        var program = gl.CreateProgram();
        foreach (var (type, source) in new[] { (VertexShader, "#version 300 es\nin vec2 position; void main() { gl_Position = vec4(position, 0.0, 1.0); }"),
            (FragmentShader, "#version 300 es\nprecision mediump float; out vec4 color; void main() { color = vec4(1.0); }") })
        {
            var shader = gl.CreateShader(type);
            gl.ShaderSource(shader, source);
            gl.CompileShader(shader);
            gl.AttachShader(program, shader);
        }

        gl.LinkProgram(program);
        gl.UseProgram(program);
        var buffer = gl.CreateBuffer();
        gl.BindBuffer(ArrayBuffer, buffer);
        gl.BufferData(ArrayBuffer, new byte[3 * 2 * sizeof(float)], StaticDraw);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        return (program!, buffer!);
    }

    [Fact]
    public void An_element_array_buffer_is_never_bound_to_a_data_target_but_to_the_copy_targets()
    {
        using var gl = NewContext();
        var indices = gl.CreateBuffer();
        gl.BindBuffer(ElementArrayBuffer, indices);

        gl.BindBuffer(ArrayBuffer, indices);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBufferBase(UniformBuffer, 0, indices);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBuffer(CopyReadBuffer, indices);
        Assert.Equal(0, gl.GetError());

        var data = gl.CreateBuffer();
        gl.BindBuffer(CopyWriteBuffer, data);
        gl.BindBuffer(UniformBuffer, data);
        gl.BindBuffer(ElementArrayBuffer, data);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.True(gl.IsObject(data));
    }

    [Fact]
    public void CopyBufferSubData_checks_ranges_overlap_and_kinds()
    {
        using var gl = NewContext();
        var source = gl.CreateBuffer();
        var target = gl.CreateBuffer();
        gl.BindBuffer(CopyReadBuffer, source);
        gl.BufferData(CopyReadBuffer, new byte[16], StaticDraw);
        gl.BindBuffer(CopyWriteBuffer, target);
        gl.BufferData(CopyWriteBuffer, new byte[8], StaticDraw);
        _gl.Calls.Clear();

        gl.CopyBufferSubData(CopyReadBuffer, CopyWriteBuffer, 0, 0, 16);
        Assert.Equal(InvalidValue, gl.GetError());
        gl.CopyBufferSubData(CopyReadBuffer, CopyReadBuffer, 0, 4, 8);
        Assert.Equal(InvalidValue, gl.GetError());
        Assert.Empty(_gl.Calls);

        gl.CopyBufferSubData(CopyReadBuffer, CopyWriteBuffer, 8, 0, 8);
        Assert.Equal(0, gl.GetError());
        Assert.Equal(["copyBufferSubData"], _gl.Calls);
    }

    [Fact]
    public void Each_vertex_array_object_has_its_own_element_buffer_and_arrays()
    {
        using var gl = NewContext();
        ProgramWithTriangle(gl);
        var indices = gl.CreateBuffer();
        gl.BindBuffer(ElementArrayBuffer, indices);
        gl.BufferData(ElementArrayBuffer, new byte[6], StaticDraw);

        var vao = gl.CreateVertexArray();
        gl.BindVertexArray(vao);
        Assert.Null(gl.GetParameter(ElementArrayBuffer + 2));
        Assert.Equal(false, gl.GetVertexAttrib(0, 0x8622));
        gl.DrawElements(Triangles, 3, UnsignedShort, 0);
        Assert.Equal(InvalidOperation, gl.GetError());

        gl.BindVertexArray(null);
        Assert.Same(indices, gl.GetParameter(ElementArrayBuffer + 2));
        gl.DrawElements(Triangles, 3, UnsignedShort, 0);
        Assert.Equal(0, gl.GetError());
        Assert.Contains("drawElements", _gl.Calls);
        Assert.True(gl.IsObject(vao));
    }

    [Fact]
    public void Instancing_and_32_bit_indices_are_core_and_not_extensions()
    {
        using var gl = NewContext();
        ProgramWithTriangle(gl);

        gl.DrawArraysInstanced(Triangles, 0, 3, 2);

        Assert.Equal(0, gl.GetError());
        Assert.Contains("drawArraysInstanced", _gl.Calls);
        Assert.DoesNotContain("ANGLE_instanced_arrays", gl.SupportedExtensions);
        Assert.DoesNotContain("OES_element_index_uint", gl.SupportedExtensions);
    }

    [Fact]
    public void A_uniform_block_needs_a_large_enough_buffer_at_its_binding_point()
    {
        _gl.UniformBlockSizes.Add(64);
        using var gl = NewContext();
        ProgramWithTriangle(gl);

        gl.DrawArrays(Triangles, 0, 3);
        Assert.Equal(InvalidOperation, gl.GetError());

        var small = gl.CreateBuffer();
        gl.BindBufferBase(UniformBuffer, 0, small);
        gl.BufferData(UniformBuffer, new byte[32], StaticDraw);
        gl.DrawArrays(Triangles, 0, 3);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.DoesNotContain("drawArrays", _gl.Calls);

        gl.BufferData(UniformBuffer, new byte[64], StaticDraw);
        gl.DrawArrays(Triangles, 0, 3);
        Assert.Equal(0, gl.GetError());
        Assert.Contains("drawArrays", _gl.Calls);
    }

    [Fact]
    public void Transform_feedback_conflicts_are_errors()
    {
        _gl.TransformFeedbackVaryingCount = 1;
        using var gl = NewContext();
        var (program, vertices) = ProgramWithTriangle(gl);

        gl.BeginTransformFeedback(Points);
        Assert.Equal(InvalidOperation, gl.GetError()); // no buffer bound for capture

        var capture = gl.CreateBuffer();
        gl.BindBufferBase(TransformFeedbackBuffer, 0, capture);
        gl.BufferData(TransformFeedbackBuffer, new byte[64], StaticDraw);
        gl.BeginTransformFeedback(Points);
        Assert.Equal(0, gl.GetError());

        gl.DrawArrays(Triangles, 0, 3);
        Assert.Equal(InvalidOperation, gl.GetError()); // mode differs from POINTS
        gl.DrawElements(Points, 3, UnsignedShort, 0);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.UseProgram(program);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBufferBase(TransformFeedbackBuffer, 0, vertices);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBuffer(ArrayBuffer, capture);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        gl.DrawArrays(Points, 0, 3);
        Assert.Equal(InvalidOperation, gl.GetError()); // the capture buffer is also a vertex buffer
        Assert.DoesNotContain("drawArrays", _gl.Calls);

        gl.BindBuffer(ArrayBuffer, vertices);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        gl.DrawArrays(Points, 0, 3);
        Assert.Equal(0, gl.GetError());
        gl.EndTransformFeedback();
        gl.EndTransformFeedback();
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Contains("drawArrays", _gl.Calls);
    }

    [Fact]
    public void TexImage_follows_the_format_and_type_table()
    {
        using var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());

        gl.TexImage2D(Texture2D, 0, R8, 2, 2, 0, Red, UnsignedByte, new byte[8], true, WebGlArrayType.Uint8);
        Assert.Equal(0, gl.GetError());
        gl.TexImage2D(Texture2D, 0, R8, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 0, Rgba32F, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 0, 0x1234, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidEnum, gl.GetError());
        gl.TexImage2D(Texture2D, 0, Rgba32F, 2, 2, 0, Rgba, Float, new byte[64], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError()); // a Float32Array is needed

        // NPOT sizes take mipmap levels in WebGL 2; an immutable texture takes no new image.
        gl.TexImage2D(Texture2D, 1, Rgba8, 3, 5, 0, Rgba, UnsignedByte, [], false, WebGlArrayType.None);
        Assert.Equal(0, gl.GetError());
        var immutable = gl.CreateTexture();
        gl.BindTexture(Texture2D, immutable);
        gl.TexStorage2D(Texture2D, 1, Rgba8, 4, 4);
        gl.TexImage2D(Texture2D, 0, Rgba8, 4, 4, 0, Rgba, UnsignedByte, [], false, WebGlArrayType.None);
        Assert.Equal(InvalidOperation, gl.GetError());
    }

    [Fact]
    public void TexImage3D_checks_its_target_and_rejects_flipY()
    {
        using var gl = NewContext();
        gl.BindTexture(Texture3D, gl.CreateTexture());

        gl.TexImage3D(Texture2D, 0, Rgba8, 2, 2, 2, 0, Rgba, UnsignedByte, new byte[32], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidEnum, gl.GetError());
        gl.TexImage3D(Texture3D, 0, Rgba8, 2, 2, 2, 0, Rgba, UnsignedByte, new byte[31], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.PixelStorei(UnpackFlipY, 1);
        gl.TexImage3D(Texture3D, 0, Rgba8, 2, 2, 2, 0, Rgba, UnsignedByte, new byte[32], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.DoesNotContain("texImage3D", _gl.Calls);

        gl.PixelStorei(UnpackFlipY, 0);
        gl.TexImage3D(Texture3D, 0, Rgba8, 2, 2, 2, 0, Rgba, UnsignedByte, new byte[32], true, WebGlArrayType.Uint8);
        Assert.Equal(0, gl.GetError());
        Assert.Contains("texImage3D", _gl.Calls);
    }

    [Fact]
    public void ReadPixels_goes_into_the_pack_buffer_only_with_one_bound_and_large_enough()
    {
        using var gl = NewContext();

        gl.ReadPixels(0, 0, 2, 2, Rgba, UnsignedByte, 0L);
        Assert.Equal(InvalidOperation, gl.GetError());

        var pack = gl.CreateBuffer();
        gl.BindBuffer(PixelPackBuffer, pack);
        gl.BufferData(PixelPackBuffer, new byte[16], StreamRead);
        gl.ReadPixels(0, 0, 2, 2, Rgba, UnsignedByte, new byte[16], WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError()); // an ArrayBufferView while a pack buffer is bound
        gl.ReadPixels(0, 0, 2, 2, Rgba, UnsignedByte, 4L);
        Assert.Equal(InvalidOperation, gl.GetError()); // 4 + 16 bytes do not fit
        Assert.DoesNotContain(_gl.Calls, c => c.StartsWith("readPixelsToBuffer", StringComparison.Ordinal));

        gl.ReadPixels(0, 0, 2, 2, Rgba, UnsignedByte, 0L);
        Assert.Equal(0, gl.GetError());
        Assert.Contains("readPixelsToBuffer:0", _gl.Calls);
    }

    [Fact]
    public void GLSL_ES_3_00_compiles_only_in_WebGL_2()
    {
        const string source = "#version 300 es\nin vec4 position; flat out int id; void main() { id = 1; gl_Position = position; }";
        using var gl2 = NewContext();
        using var gl1 = new WebGlContext(new FakeGles(), 16, 16, new WebGlContextAttributes(), () => { }, () => { });

        var shader2 = gl2.CreateShader(VertexShader);
        gl2.ShaderSource(shader2, source);
        gl2.CompileShader(shader2);
        var shader1 = gl1.CreateShader(VertexShader);
        gl1.ShaderSource(shader1, source);
        gl1.CompileShader(shader1);

        Assert.Equal(true, gl2.GetShaderParameter(shader2, CompileStatus));
        Assert.Equal(false, gl1.GetShaderParameter(shader1, CompileStatus));
        Assert.Contains("'300' : client/version number not supported", gl1.GetShaderInfoLog(shader1));
    }

    [Fact]
    public void Queries_keep_their_target_and_one_is_active_per_target()
    {
        using var gl = NewContext();
        var query = gl.CreateQuery();
        var other = gl.CreateQuery();

        gl.BeginQuery(AnySamplesPassed, query);
        gl.BeginQuery(AnySamplesPassed, other);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Same(query, gl.GetQuery(AnySamplesPassed, 0x8865));
        gl.GetQueryParameter(query, 0x8867);
        Assert.Equal(InvalidOperation, gl.GetError()); // still active
        gl.EndQuery(AnySamplesPassed);
        gl.BeginQuery(TransformFeedbackPrimitivesWritten, query);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void Sync_objects_never_block_the_engine_thread()
    {
        using var gl = NewContext();
        var sync = gl.FenceSync(SyncGpuCommandsComplete, 0);

        Assert.Equal(0x911D, gl.ClientWaitSync(sync, 0, 1000)); // WAIT_FAILED
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.WaitSync(sync, 0, 0);
        Assert.Equal(InvalidValue, gl.GetError());
        Assert.Equal(0x9116, gl.GetSyncParameter(sync, 0x9112)); // SYNC_FENCE
        Assert.Null(gl.FenceSync(0x1234, 0));
        Assert.Equal(InvalidEnum, gl.GetError());
    }

    [Fact]
    public void Uploads_from_the_unpack_buffer_check_the_buffer_the_offset_and_the_flags()
    {
        const int PixelUnpackBuffer = 0x88EC;
        using var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());

        gl.TexImage2D(Texture2D, 0, Rgba8, 2, 2, 0, Rgba, UnsignedByte, 0L);
        Assert.Equal(InvalidOperation, gl.GetError()); // no unpack buffer
        var unpack = gl.CreateBuffer();
        gl.BindBuffer(PixelUnpackBuffer, unpack);
        gl.BufferData(PixelUnpackBuffer, new byte[16], StaticDraw);
        gl.TexImage2D(Texture2D, 0, Rgba8, 2, 2, 0, Rgba, UnsignedByte, 4L);
        Assert.Equal(InvalidOperation, gl.GetError()); // 4 + 16 bytes do not fit
        gl.TexImage2D(Texture2D, 0, Rgba8, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError()); // client data while an unpack buffer is bound
        gl.PixelStorei(UnpackFlipY, 1);
        gl.TexImage2D(Texture2D, 0, Rgba8, 2, 2, 0, Rgba, UnsignedByte, 0L);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.DoesNotContain(_gl.Calls, c => c.StartsWith("texImage2D", StringComparison.Ordinal));

        gl.PixelStorei(UnpackFlipY, 0);
        gl.TexImage2D(Texture2D, 0, Rgba8, 2, 2, 0, Rgba, UnsignedByte, 0L);
        Assert.Equal(0, gl.GetError());
        Assert.Contains("texImage2DFromBuffer:0", _gl.Calls);
    }

    [Fact]
    public void DOM_sources_fill_the_sized_formats_of_WebGL_2()
    {
        const int Rg = 0x8227, Rg8ui = 0x8238, RgInteger = 0x8228, Rgba16F = 0x881A, HalfFloat = 0x140B, R8Snorm = 0x8F94, Byte = 0x1400,
            UnpackSkipPixels = 0x0CF4;
        using var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());
        // Two pixels of an ImageData (not premultiplied): orange, then half-transparent blue.
        var source = new WebGlPixels(2, 1, [255, 128, 0, 255, 0, 0, 255, 128], Premultiplied: false);

        gl.TexImage2D(Texture2D, 0, R8, Red, UnsignedByte, source);
        Assert.Equal((byte[])[255, 0], _gl.LastTexImage);
        gl.TexImage2D(Texture2D, 0, Rg8ui, RgInteger, UnsignedByte, source);
        Assert.Equal((byte[])[255, 128, 0, 0], _gl.LastTexImage);
        gl.TexImage2D(Texture2D, 0, Rgba16F, Rgba, HalfFloat, source);
        Assert.Equal(BitConverter.HalfToUInt16Bits((Half)1f), BitConverter.ToUInt16(_gl.LastTexImage!, 0));
        Assert.Equal(0, gl.GetError());

        // With an explicit size the rectangle starts at UNPACK_SKIP_PIXELS; outside the source it is an error.
        gl.PixelStorei(UnpackSkipPixels, 1);
        gl.TexImage2D(Texture2D, 0, Rg8ui, 1, 1, 0, Rg, UnsignedByte, source);
        Assert.Equal(InvalidOperation, gl.GetError()); // RG8UI takes RG_INTEGER
        gl.TexImage2D(Texture2D, 0, 0x822B, 1, 1, 0, Rg, UnsignedByte, source);
        Assert.Equal(0, gl.GetError());
        Assert.Equal((byte[])[0, 0], _gl.LastTexImage);
        gl.TexImage2D(Texture2D, 0, 0x822B, 2, 1, 0, Rg, UnsignedByte, source);
        Assert.Equal(InvalidOperation, gl.GetError());

        gl.PixelStorei(UnpackSkipPixels, 0);
        gl.TexImage2D(Texture2D, 0, R8Snorm, Red, Byte, source);
        Assert.Equal(InvalidOperation, gl.GetError()); // not in the TexImageSource table
    }

    [Fact]
    public void A_query_result_is_not_waited_for()
    {
        using var gl = NewContext();
        var query = gl.CreateQuery();
        gl.BeginQuery(AnySamplesPassed, query);
        gl.EndQuery(AnySamplesPassed);

        Assert.Equal(false, gl.GetQueryParameter(query, 0x8866));
        Assert.DoesNotContain("getQueryObject:8866", _gl.Calls);

        _gl.QueryAvailable = true;
        Assert.Equal(true, gl.GetQueryParameter(query, 0x8866));
        Assert.Contains("getQueryObject:8866", _gl.Calls);
    }
}
