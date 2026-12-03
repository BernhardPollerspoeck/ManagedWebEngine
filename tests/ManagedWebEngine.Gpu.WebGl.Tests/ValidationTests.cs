namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>The validation layer (WebGL 1.0, section 6) against the fake GL: invalid calls are errors and never reach the driver.</summary>
public sealed class ValidationTests
{
    private const int ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, StaticDraw = 0x88E4, Float = 0x1406, UnsignedShort = 0x1403,
        Triangles = 4, InvalidEnum = 0x0500, InvalidValue = 0x0501, InvalidOperation = 0x0502, InvalidFramebufferOperation = 0x0506,
        Framebuffer = 0x8D40, Renderbuffer = 0x8D41, ColorAttachment0 = 0x8CE0, DepthAttachment = 0x8D00, Rgba4 = 0x8056,
        DepthComponent16 = 0x81A5, Texture2D = 0x0DE1, Rgba = 0x1908, Rgb = 0x1907, UnsignedByte = 0x1401, VertexShader = 0x8B31,
        FragmentShader = 0x8B30, CompileStatus = 0x8B81, ColorBufferBit = 0x4000;

    private readonly FakeGles _gl = new();
    private readonly List<string> _warnings = [];

    private WebGlContext NewContext(FakeGles? gl = null)
    {
        var context = new WebGlContext(gl ?? _gl, 16, 16, new WebGlContextAttributes(), () => { }, () => { });
        context.Warning = _warnings.Add;
        (gl ?? _gl).Calls.Clear();
        return context;
    }

    // A linked program in use, with "position" (location 0) enabled on a buffer of three vec2 vertices.
    private static IWebGlObject ProgramWithTriangle(WebGlContext gl)
    {
        var program = gl.CreateProgram();
        foreach (var (type, source) in new[] { (VertexShader, "attribute vec2 position; void main() { gl_Position = vec4(position, 0.0, 1.0); }"),
            (FragmentShader, "precision mediump float; uniform vec4 color; void main() { gl_FragColor = color; }") })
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
        return program!;
    }

    [Fact]
    public void A_draw_within_the_buffers_reaches_the_driver()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);

        gl.DrawArrays(Triangles, 0, 3);

        Assert.Equal(0, gl.GetError());
        Assert.Contains("drawArrays", _gl.Calls);
    }

    [Fact]
    public void A_draw_past_the_end_of_an_enabled_attribute_buffer_is_INVALID_OPERATION_with_Chromes_warning()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);

        gl.DrawArrays(Triangles, 1, 3);

        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Equal(0, gl.GetError());
        Assert.DoesNotContain("drawArrays", _gl.Calls);
        Assert.Equal(["WebGL: INVALID_OPERATION: drawArrays: attempt to access out of range vertices in attribute 0"], _warnings);
    }

    [Fact]
    public void An_index_beyond_the_vertices_makes_drawElements_INVALID_OPERATION()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);
        var indices = gl.CreateBuffer();
        gl.BindBuffer(ElementArrayBuffer, indices);
        gl.BufferData(ElementArrayBuffer, Shorts(0, 1, 2, 3), StaticDraw);

        gl.DrawElements(Triangles, 3, UnsignedShort, 0);
        Assert.Equal(0, gl.GetError());
        gl.DrawElements(Triangles, 3, UnsignedShort, 2);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.DrawElements(Triangles, 3, UnsignedShort, 4);
        Assert.Equal(InvalidOperation, gl.GetError());

        Assert.Single(_gl.Calls, "drawElements");
        Assert.Equal(
            ["WebGL: INVALID_OPERATION: drawElements: attempt to access out of range vertices in attribute 0",
                "WebGL: INVALID_OPERATION: drawElements: insufficient buffer size"],
            _warnings);
    }

    [Fact]
    public void Changing_the_index_buffer_with_bufferSubData_is_checked_too()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);
        gl.BindBuffer(ElementArrayBuffer, gl.CreateBuffer());
        gl.BufferData(ElementArrayBuffer, Shorts(0, 1, 2), StaticDraw);

        gl.BufferSubData(ElementArrayBuffer, 2, Shorts(7));
        gl.DrawElements(Triangles, 3, UnsignedShort, 0);

        Assert.Equal(InvalidOperation, gl.GetError());
    }

    [Fact]
    public void Drawing_into_an_incomplete_framebuffer_is_INVALID_FRAMEBUFFER_OPERATION()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);
        var framebuffer = gl.CreateFramebuffer();
        gl.BindFramebuffer(Framebuffer, framebuffer);
        Assert.Equal(0x8CD7, gl.CheckFramebufferStatus(Framebuffer));

        var color = gl.CreateRenderbuffer();
        gl.BindRenderbuffer(Renderbuffer, color);
        gl.RenderbufferStorage(Renderbuffer, Rgba4, 8, 8);
        gl.FramebufferRenderbuffer(Framebuffer, ColorAttachment0, Renderbuffer, color);
        var depth = gl.CreateRenderbuffer();
        gl.BindRenderbuffer(Renderbuffer, depth);
        gl.RenderbufferStorage(Renderbuffer, DepthComponent16, 4, 4);
        gl.FramebufferRenderbuffer(Framebuffer, DepthAttachment, Renderbuffer, depth);

        Assert.Equal(0x8CD9, gl.CheckFramebufferStatus(Framebuffer));
        gl.Clear(ColorBufferBit);
        Assert.Equal(InvalidFramebufferOperation, gl.GetError());
        gl.DrawArrays(Triangles, 0, 3);
        Assert.Equal(InvalidFramebufferOperation, gl.GetError());

        // The wrong format at the depth attachment is incomplete too; with matching sizes it is complete.
        gl.RenderbufferStorage(Renderbuffer, Rgba4, 8, 8);
        Assert.Equal(0x8CD6, gl.CheckFramebufferStatus(Framebuffer));
        gl.RenderbufferStorage(Renderbuffer, DepthComponent16, 8, 8);
        Assert.Equal(0x8CD5, gl.CheckFramebufferStatus(Framebuffer));
        gl.DrawArrays(Triangles, 0, 3);

        Assert.Equal(0, gl.GetError());
        Assert.DoesNotContain($"clear:{ColorBufferBit}", _gl.Calls);
        Assert.Single(_gl.Calls, "drawArrays");
    }

    [Fact]
    public void Invalid_enums_are_INVALID_ENUM()
    {
        var gl = NewContext();

        gl.BindBuffer(0x1234, gl.CreateBuffer());
        Assert.Equal(InvalidEnum, gl.GetError());
        gl.Enable(0x0B10);
        Assert.Equal(InvalidEnum, gl.GetError());
        gl.BindTexture(Texture2D, gl.CreateTexture());
        gl.TexImage2D(Texture2D, 0, Rgba, 1, 1, 0, Rgba, 0x1404, new byte[4], true, WebGlArrayType.Int32);
        Assert.Equal(InvalidEnum, gl.GetError());
        Assert.Null(gl.GetParameter(0x9999));
        Assert.Equal(InvalidEnum, gl.GetError());
        Assert.Null(gl.CreateShader(0x1234));
        Assert.Equal(InvalidEnum, gl.GetError());

        Assert.DoesNotContain("bindBuffer", _gl.Calls);
        Assert.Equal("WebGL: INVALID_ENUM: bindBuffer: invalid target", _warnings[0]);
    }

    [Fact]
    public void Texture_formats_and_types_and_the_data_size_are_checked()
    {
        var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());

        // internalformat must equal format; 5_6_5 only with RGB; the view must match the type and hold the whole image.
        gl.TexImage2D(Texture2D, 0, Rgb, 1, 1, 0, Rgba, UnsignedByte, new byte[4], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 0, Rgba, 1, 1, 0, Rgba, 0x8363, new byte[2], true, WebGlArrayType.Uint16);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 0, Rgba, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Float32);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 0, Rgba, 2, 2, 0, Rgba, UnsignedByte, new byte[15], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.TexImage2D(Texture2D, 1, Rgba, 3, 3, 0, Rgba, UnsignedByte, new byte[36], true, WebGlArrayType.Uint8);
        Assert.Equal(InvalidValue, gl.GetError());
        Assert.DoesNotContain("texImage2D", _gl.Calls);

        gl.TexImage2D(Texture2D, 0, Rgba, 2, 2, 0, Rgba, UnsignedByte, new byte[16], true, WebGlArrayType.Uint8);
        gl.TexImage2D(Texture2D, 0, Rgb, Rgb, UnsignedByte, new WebGlPixels(1, 1, [255, 0, 0, 255], Premultiplied: true));
        Assert.Equal(0, gl.GetError());
        Assert.Equal(2, _gl.Calls.Count(c => c == "texImage2D"));
    }

    [Fact]
    public void Using_a_deleted_object_is_INVALID_OPERATION()
    {
        var gl = NewContext();
        var buffer = gl.CreateBuffer();
        gl.BindBuffer(ArrayBuffer, buffer);

        gl.Delete(buffer);
        Assert.Null(gl.GetParameter(0x8894));
        Assert.False(gl.IsObject(buffer));
        gl.BindBuffer(ArrayBuffer, buffer);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Equal("WebGL: INVALID_OPERATION: bindBuffer: attempt to use a deleted object", _warnings.Single());

        var shader = gl.CreateShader(VertexShader);
        gl.Delete(shader);
        gl.CompileShader(shader);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.DoesNotContain("compileShader", _gl.Calls);
    }

    [Fact]
    public void An_object_of_another_context_is_INVALID_OPERATION()
    {
        var gl = NewContext();
        var other = NewContext(new FakeGles());
        var foreign = other.CreateBuffer();
        var foreignProgram = ProgramWithTriangle(other);

        gl.BindBuffer(ArrayBuffer, foreign);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.UseProgram(foreignProgram);
        Assert.Equal(InvalidOperation, gl.GetError());
        Assert.Null(gl.GetUniformLocation(foreignProgram, "color"));
        Assert.Equal(InvalidOperation, gl.GetError());

        Assert.All(_warnings, w => Assert.EndsWith("object does not belong to this context", w, StringComparison.Ordinal));
        Assert.Equal(0, other.GetError());
    }

    [Fact]
    public void Objects_of_a_lost_context_are_invalid_after_it_is_restored()
    {
        var gl = NewContext();
        var buffer = gl.CreateBuffer();

        gl.LoseContext();
        Assert.True(gl.IsContextLost);
        Assert.Equal(0x9242, gl.GetError());
        Assert.Equal(0, gl.GetError());
        Assert.Null(gl.CreateBuffer());
        gl.RestoreContext();

        gl.BindBuffer(ArrayBuffer, buffer);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBuffer(ArrayBuffer, gl.CreateBuffer());
        Assert.Equal(0, gl.GetError());
    }

    [Theory]
    [InlineData("attribute vec4 webgl_position; void main() { gl_Position = webgl_position; }", "'webgl_position' : identifiers starting with \"webgl_\"")]
    [InlineData("attribute vec4 a__b; void main() { gl_Position = a__b; }", "'a__b' : identifiers containing two consecutive underscores")]
    [InlineData("attribute vec4 class; void main() { gl_Position = class; }", "'class' : Illegal use of reserved word")]
    [InlineData("void main() { gl_Position = vec4(1.0); } // ok\né", "invalid character")]
    [InlineData("#extension GL_OES_standard_derivatives : enable\nvoid main() { }", "'GL_OES_standard_derivatives' : extension is not supported")]
    public void Invalid_shader_source_fails_to_compile_before_the_driver_sees_it(string source, string error)
    {
        var gl = NewContext();
        var shader = gl.CreateShader(VertexShader);

        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);

        Assert.Equal(false, gl.GetShaderParameter(shader, CompileStatus));
        Assert.Contains(error, gl.GetShaderInfoLog(shader), StringComparison.Ordinal);
        Assert.DoesNotContain("compileShader", _gl.Calls);
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void An_identifier_longer_than_256_characters_fails_and_non_ascii_comments_are_allowed()
    {
        var gl = NewContext();
        var shader = gl.CreateShader(VertexShader);

        gl.ShaderSource(shader, $"attribute vec4 {new string('a', 257)}; void main() {{ }}");
        gl.CompileShader(shader);
        Assert.Contains("Identifier name is too long", gl.GetShaderInfoLog(shader), StringComparison.Ordinal);

        gl.ShaderSource(shader, "// Grüße\nattribute vec4 p; /* é */ void main() { gl_Position = p; }");
        gl.CompileShader(shader);
        Assert.Equal(true, gl.GetShaderParameter(shader, CompileStatus));
    }

    [Fact]
    public void Uniform_and_attribute_limits_and_types_are_checked()
    {
        var gl = NewContext();
        var program = ProgramWithTriangle(gl);
        var color = gl.GetUniformLocation(program, "color");

        gl.Uniformf(color, 4, [1, 0, 0, 1]);
        Assert.Equal(0, gl.GetError());
        gl.Uniformi(color, 4, [1, 0, 0, 1]);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.Uniformf(color, 4, [1, 0, 0, 1, 1, 0, 0, 1]);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.Uniformf(color, 4, [1, 0, 0]);
        Assert.Equal(InvalidValue, gl.GetError());
        gl.VertexAttribPointer(16, 2, Float, false, 0, 0);
        Assert.Equal(InvalidValue, gl.GetError());
        gl.VertexAttribPointer(0, 2, Float, false, 256, 0);
        Assert.Equal(InvalidValue, gl.GetError());
        gl.VertexAttribPointer(0, 2, Float, false, 6, 0);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.EnableVertexAttribArray(16);
        Assert.Equal(InvalidValue, gl.GetError());

        Assert.Single(_gl.Calls, "uniform4fv");
    }

    [Fact]
    public void Only_the_first_32_errors_are_warned_about()
    {
        var gl = NewContext();

        for (var i = 0; i < 40; i++)
        {
            gl.Enable(0);
        }

        Assert.Equal(33, _warnings.Count);
        Assert.Equal("WebGL: too many errors, no more errors will be reported to the console for this context.", _warnings[^1]);
    }

    [Fact]
    public void A_texture_defined_without_pixels_starts_as_zeros()
    {
        var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());

        gl.TexImage2D(Texture2D, 0, Rgb, 3, 2, 0, Rgb, UnsignedByte, [], false, WebGlArrayType.None);

        // The driver allocates the image, then its two rows of 9 bytes are written with zeros.
        Assert.Empty(_gl.LastTexImage!);
        Assert.Equal([18], _gl.TexSubImageSizes);
        Assert.True(_gl.TexSubImageAllZero);
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void A_huge_texture_without_pixels_is_zeroed_in_small_blocks()
    {
        var gl = NewContext();
        Assert.True(gl.EnableExtension("OES_texture_float"));
        gl.BindTexture(Texture2D, gl.CreateTexture());

        // 4096×4096 RGBA float, the fake driver's MAX_TEXTURE_SIZE: 256 MiB, never one managed buffer.
        gl.TexImage2D(Texture2D, 0, Rgba, 4096, 4096, 0, Rgba, Float, [], false, WebGlArrayType.None);

        Assert.Equal(0, gl.GetError());
        Assert.All(_gl.TexSubImageSizes, size => Assert.True(size <= 1 << 20, $"{size}"));
        Assert.Equal(4096L * 4096 * 16, _gl.TexSubImageSizes.Sum(size => (long)size));
        Assert.True(_gl.TexSubImageAllZero);
    }

    [Theory]
    [InlineData(30000, 15000, 4096, 2048)]
    [InlineData(32768, 32768, 4096, 4096)]
    [InlineData(20000, 20000, 4096, 4096)]
    [InlineData(300, 150, 300, 150)]
    [InlineData(0, 0, 1, 1)]
    public void The_drawing_buffer_is_kept_within_the_drivers_limits(int width, int height, int bufferWidth, int bufferHeight)
    {
        var context = new WebGlContext(_gl, width, height, new WebGlContextAttributes(), () => { }, () => { });

        Assert.Equal((bufferWidth, bufferHeight), (context.Width, context.Height));
        var frame = context.Present();
        Assert.Equal((bufferWidth, bufferHeight), (frame!.Width, frame.Height));
        Assert.False(context.Resize(width, height));
        Assert.True(context.Resize(64, 32));
        Assert.Equal((64, 32), (context.Width, context.Height));
    }

    [Fact]
    public void New_renderbuffer_storage_is_cleared_before_its_first_use_only()
    {
        var gl = NewContext();
        ProgramWithTriangle(gl);
        gl.BindFramebuffer(Framebuffer, gl.CreateFramebuffer());
        var color = gl.CreateRenderbuffer();
        gl.BindRenderbuffer(Renderbuffer, color);
        gl.RenderbufferStorage(Renderbuffer, Rgba4, 8, 8);
        gl.FramebufferRenderbuffer(Framebuffer, ColorAttachment0, Renderbuffer, color);
        var depth = gl.CreateRenderbuffer();
        gl.BindRenderbuffer(Renderbuffer, depth);
        gl.RenderbufferStorage(Renderbuffer, DepthComponent16, 8, 8);
        gl.FramebufferRenderbuffer(Framebuffer, DepthAttachment, Renderbuffer, depth);

        gl.DrawArrays(Triangles, 0, 3);
        gl.DrawArrays(Triangles, 0, 3);
        gl.BindRenderbuffer(Renderbuffer, color);
        gl.RenderbufferStorage(Renderbuffer, Rgba4, 8, 8);
        var pixel = new byte[4];
        gl.ReadPixels(0, 0, 1, 1, Rgba, UnsignedByte, pixel, WebGlArrayType.Uint8);

        Assert.Equal([$"clear:{ColorBufferBit | 0x100}", "drawArrays", "drawArrays", $"clear:{ColorBufferBit}"],
            _gl.Calls.Where(c => c.StartsWith("clear", StringComparison.Ordinal) || c == "drawArrays"));
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void BufferData_by_size_checks_first_writes_zeros_and_reports_a_huge_size_as_OUT_OF_MEMORY()
    {
        var gl = NewContext();

        gl.BufferData(ArrayBuffer, 64, StaticDraw);
        Assert.Equal(InvalidOperation, gl.GetError());
        gl.BindBuffer(ArrayBuffer, gl.CreateBuffer());
        gl.BufferData(ArrayBuffer, 3_000_000_000, StaticDraw);
        Assert.Equal(0x0505, gl.GetError());
        gl.BufferData(ArrayBuffer, 3_000_000_000, 0x1234);
        Assert.Equal(InvalidEnum, gl.GetError());
        Assert.Empty(_gl.BufferDataSizes);

        gl.BufferData(ArrayBuffer, 3_000_000, StaticDraw);

        Assert.Equal(0, gl.GetError());
        Assert.Equal([3_000_000L], _gl.BufferDataSizes);
        Assert.Equal(3_000_000, _gl.BufferSubDataBytes);
        Assert.True(_gl.BufferSubDataAllZero);
        Assert.Equal(3_000_000, gl.GetBufferParameter(ArrayBuffer, 0x8764));
    }

    [Fact]
    public void Copying_from_outside_the_framebuffer_gives_zero_texels()
    {
        var gl = NewContext();
        gl.BindTexture(Texture2D, gl.CreateTexture());

        gl.CopyTexImage2D(Texture2D, 0, Rgba, 12, -2, 8, 8, 0);
        Assert.Empty(_gl.LastTexImage!);
        Assert.Equal(8 * 8 * 4, _gl.TexSubImageSizes.Sum());
        Assert.True(_gl.TexSubImageAllZero);
        gl.CopyTexSubImage2D(Texture2D, 0, 0, 0, -4, 0, 8, 8);
        gl.CopyTexImage2D(Texture2D, 0, Rgba, 0, 0, 16, 16, 0);

        // The drawing buffer is 16×16: the copies take only the part inside it.
        Assert.Equal(["copyTexSubImage2D:0,2,12,0,4,6", "copyTexSubImage2D:4,0,0,0,4,8", "copyTexImage2D:0,0,16,16"],
            _gl.Calls.Where(c => c.StartsWith("copyTex", StringComparison.Ordinal)));
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void A_cleared_drawing_buffer_without_alpha_is_opaque_black()
    {
        var context = new WebGlContext(_gl, 4, 4, new WebGlContextAttributes { Alpha = false }, () => { }, () => { });

        context.Present();
        var cleared = context.Snapshot();

        Assert.NotNull(cleared);
        Assert.Equal((byte[])[0, 0, 0, 255], cleared.Pixels.Span[..4].ToArray());
    }

    [Fact]
    public void A_disposed_context_is_lost()
    {
        var gl = NewContext();

        gl.Dispose();

        Assert.True(gl.IsContextLost);
        Assert.Null(gl.CreateBuffer());
    }

    private static byte[] Shorts(params ushort[] values) => [.. values.SelectMany(BitConverter.GetBytes)];
}
