using System.Runtime.InteropServices;

namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>
/// WebGL 2 (#1221) on the platform's GLES 3 (llvmpipe in a container without GPU, ANGLE in the Windows CI job): each feature
/// draws or captures, and the result is read back. Where EGL and GLES do not load, every test is skipped.
/// </summary>
public sealed class WebGl2IntegrationTests
{
    private const int Size = 16;
    private const int ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, UniformBuffer = 0x8A11, TransformFeedbackBuffer = 0x8C8E,
        CopyReadBuffer = 0x8F36, StaticDraw = 0x88E4, StaticRead = 0x88E5, Float = 0x1406, UnsignedByte = 0x1401, UnsignedShort = 0x1403,
        Triangles = 4, TriangleStrip = 5, Points = 0, ColorBufferBit = 0x4000, Rgba = 0x1908, Rgba8 = 0x8058, Texture2D = 0x0DE1,
        Texture3D = 0x806F, Nearest = 0x2600, TextureMinFilter = 0x2801, TextureMagFilter = 0x2800, VertexShader = 0x8B31,
        FragmentShader = 0x8B30, Framebuffer = 0x8D40, ColorAttachment0 = 0x8CE0, ReadFramebuffer = 0x8CA8, InterleavedAttribs = 0x8C8C,
        RasterizerDiscard = 0x8C89;

    private static IWebGl2Context NewContext()
    {
        if (WebGlBackend.TryCreate() is not { } backend)
        {
            Assert.Skip("No EGL and GLES on this machine (Mesa's libEGL.so.1 and libGLESv2.so.2, or ANGLE on Windows).");
            return null!;
        }

        var context = backend.CreateContext2(Size, Size, new WebGlContextAttributes { PreserveDrawingBuffer = true });
        Assert.NotNull(context);
        return context;
    }

    private static IWebGlObject Program(IWebGl2Context gl, string vertex, string fragment, string[]? varyings = null)
    {
        var program = gl.CreateProgram();
        foreach (var (type, source) in new[] { (VertexShader, vertex), (FragmentShader, fragment) })
        {
            var shader = gl.CreateShader(type);
            gl.ShaderSource(shader, source);
            gl.CompileShader(shader);
            Assert.True(gl.GetShaderParameter(shader, 0x8B81) is true, gl.GetShaderInfoLog(shader));
            gl.AttachShader(program, shader);
        }

        if (varyings is not null)
        {
            gl.TransformFeedbackVaryings(program, varyings, InterleavedAttribs);
        }

        gl.LinkProgram(program);
        Assert.True(gl.GetProgramParameter(program, 0x8B82) is true, gl.GetProgramInfoLog(program));
        gl.UseProgram(program);
        return program!;
    }

    private static IWebGlObject Buffer(IWebGl2Context gl, int target, params float[] values)
    {
        var buffer = gl.CreateBuffer();
        gl.BindBuffer(target, buffer);
        gl.BufferData(target, MemoryMarshal.AsBytes(values.AsSpan()), StaticDraw);
        return buffer!;
    }

    private static byte[] Pixel(IWebGl2Context gl, int x, int y)
    {
        var pixel = new byte[4];
        gl.ReadPixels(x, y, 1, 1, Rgba, UnsignedByte, pixel, WebGlArrayType.Uint8);
        return pixel;
    }

    private const string Quad = "#version 300 es\nin vec2 position; void main() { gl_Position = vec4(position, 0.0, 1.0); }";
    private static readonly float[] QuadVertices = [-1, -1, 1, -1, -1, 1, 1, 1];

    [Fact]
    public void A_vertex_array_object_keeps_its_arrays_and_element_buffer()
    {
        using var gl = NewContext();
        Program(gl, Quad, "#version 300 es\nprecision mediump float; out vec4 color; void main() { color = vec4(0.0, 1.0, 0.0, 1.0); }");
        var vao = gl.CreateVertexArray();
        gl.BindVertexArray(vao);
        Buffer(gl, ArrayBuffer, QuadVertices);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        gl.BindBuffer(ElementArrayBuffer, gl.CreateBuffer());
        gl.BufferData(ElementArrayBuffer, MemoryMarshal.AsBytes<ushort>([0, 1, 2, 2, 1, 3]), StaticDraw);
        gl.BindVertexArray(null);

        gl.BindVertexArray(vao);
        gl.DrawElements(Triangles, 6, UnsignedShort, 0);

        Assert.Equal(0, gl.GetError());
        Assert.Equal((byte[])[0, 255, 0, 255], Pixel(gl, 8, 8));
    }

    [Fact]
    public void A_uniform_buffer_feeds_a_uniform_block()
    {
        using var gl = NewContext();
        var program = Program(gl, Quad,
            "#version 300 es\nprecision mediump float; layout(std140) uniform Colors { vec4 tint; }; out vec4 color; void main() { color = tint; }");
        Buffer(gl, ArrayBuffer, QuadVertices);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        var block = gl.GetUniformBlockIndex(program, "Colors");
        gl.UniformBlockBinding(program, block, 1);
        gl.BindBufferBase(UniformBuffer, 1, Buffer(gl, UniformBuffer, 1, 0, 1, 1));

        gl.DrawArrays(TriangleStrip, 0, 4);

        Assert.Equal(0, gl.GetError());
        Assert.Equal((byte[])[255, 0, 255, 255], Pixel(gl, 8, 8));
    }

    [Fact]
    public void An_instanced_draw_places_each_instance_by_its_attribute()
    {
        using var gl = NewContext();
        Program(gl, "#version 300 es\nin vec2 position; in float offset; void main() { gl_Position = vec4(position * 0.5 + vec2(offset, 0.0), 0.0, 1.0); }",
            "#version 300 es\nprecision mediump float; out vec4 color; void main() { color = vec4(1.0, 1.0, 0.0, 1.0); }");
        Buffer(gl, ArrayBuffer, QuadVertices);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        var offset = gl.GetAttribLocation(gl.GetParameter(0x8B8D) as IWebGlObject, "offset");
        Buffer(gl, ArrayBuffer, -0.5f, 0.5f);
        gl.EnableVertexAttribArray(offset);
        gl.VertexAttribPointer(offset, 1, Float, false, 0, 0);
        gl.VertexAttribDivisor(offset, 1);

        gl.DrawArraysInstanced(TriangleStrip, 0, 4, 2);

        Assert.Equal(0, gl.GetError());
        Assert.Equal((byte[])[255, 255, 0, 255], Pixel(gl, 2, 8)); // left instance
        Assert.Equal((byte[])[255, 255, 0, 255], Pixel(gl, 13, 8)); // right instance
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(gl, 8, 1)); // below both
    }

    [Fact]
    public void Multiple_render_targets_get_their_own_output()
    {
        using var gl = NewContext();
        Program(gl, Quad, "#version 300 es\nprecision mediump float; layout(location = 0) out vec4 a; layout(location = 1) out vec4 b; "
            + "void main() { a = vec4(1.0, 0.0, 0.0, 1.0); b = vec4(0.0, 0.0, 1.0, 1.0); }");
        Buffer(gl, ArrayBuffer, QuadVertices);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        var framebuffer = gl.CreateFramebuffer();
        gl.BindFramebuffer(Framebuffer, framebuffer);
        foreach (var attachment in new[] { ColorAttachment0, ColorAttachment0 + 1 })
        {
            gl.BindTexture(Texture2D, gl.CreateTexture());
            gl.TexStorage2D(Texture2D, 1, Rgba8, Size, Size);
            gl.FramebufferTexture2D(Framebuffer, attachment, Texture2D, gl.GetParameter(0x8069) as IWebGlObject, 0);
        }

        gl.DrawBuffers([ColorAttachment0, ColorAttachment0 + 1]);
        gl.DrawArrays(TriangleStrip, 0, 4);

        gl.ReadBuffer(ColorAttachment0);
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(gl, 8, 8));
        gl.ReadBuffer(ColorAttachment0 + 1);
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(gl, 8, 8));
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void A_3D_texture_is_sampled_at_its_layer()
    {
        using var gl = NewContext();
        Program(gl, Quad, "#version 300 es\nprecision mediump float; precision mediump sampler3D; uniform sampler3D volume; out vec4 color; "
            + "void main() { color = texture(volume, vec3(0.5, 0.5, 0.75)); }");
        Buffer(gl, ArrayBuffer, QuadVertices);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, Float, false, 0, 0);
        gl.BindTexture(Texture3D, gl.CreateTexture());
        gl.TexParameteri(Texture3D, TextureMinFilter, Nearest);
        gl.TexParameteri(Texture3D, TextureMagFilter, Nearest);
        // 1×1×2: layer 0 red, layer 1 cyan.
        gl.TexImage3D(Texture3D, 0, Rgba8, 1, 1, 2, 0, Rgba, UnsignedByte, [255, 0, 0, 255, 0, 255, 255, 255], true, WebGlArrayType.Uint8);

        gl.DrawArrays(TriangleStrip, 0, 4);

        Assert.Equal(0, gl.GetError());
        Assert.Equal((byte[])[0, 255, 255, 255], Pixel(gl, 8, 8));
    }

    [Fact]
    public void Transform_feedback_captures_the_vertex_shader_output()
    {
        using var gl = NewContext();
        Program(gl, "#version 300 es\nin float value; out float doubled; void main() { doubled = value * 2.0; gl_Position = vec4(0.0); }",
            "#version 300 es\nprecision mediump float; out vec4 color; void main() { color = vec4(1.0); }", ["doubled"]);
        Buffer(gl, ArrayBuffer, 1, 2, 3);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 1, Float, false, 0, 0);
        var capture = gl.CreateBuffer();
        gl.BindBuffer(TransformFeedbackBuffer, capture);
        gl.BufferData(TransformFeedbackBuffer, 3 * sizeof(float), StaticRead);
        gl.BindBufferBase(TransformFeedbackBuffer, 0, capture);

        gl.Enable(RasterizerDiscard);
        gl.BeginTransformFeedback(Points);
        gl.DrawArrays(Points, 0, 3);
        gl.EndTransformFeedback();
        gl.Disable(RasterizerDiscard);

        gl.BindBufferBase(TransformFeedbackBuffer, 0, null);
        gl.BindBuffer(CopyReadBuffer, capture);
        var bytes = new byte[3 * sizeof(float)];
        gl.GetBufferSubData(CopyReadBuffer, 0, bytes);
        Assert.Equal(0, gl.GetError());
        Assert.Equal([2f, 4f, 6f], MemoryMarshal.Cast<byte, float>(bytes).ToArray());
    }
}
