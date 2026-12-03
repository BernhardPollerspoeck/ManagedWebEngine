namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>
/// The real backend on the platform's GL (llvmpipe in a container without GPU, ANGLE in the Windows CI job). Where EGL
/// and GLES do not load (the agent container has no Mesa EGL), every test is skipped and report.md says why.
/// </summary>
public sealed class WebGlIntegrationTests
{
    private const int Size = 16;
    private const int ArrayBuffer = 0x8892, StaticDraw = 0x88E4, Float = 0x1406, Triangles = 4, TriangleStrip = 5, ColorBufferBit = 0x4000,
        DepthBufferBit = 0x100, DepthTest = 0x0B71, Rgba = 0x1908, UnsignedByte = 0x1401, Texture2D = 0x0DE1, Nearest = 0x2600,
        TextureMinFilter = 0x2801, TextureMagFilter = 0x2800, VertexShader = 0x8B31, FragmentShader = 0x8B30;

    private static IWebGlContext NewContext(bool depth = true)
    {
        var backend = WebGlBackend.TryCreate();
        if (backend is null)
        {
            Assert.Skip("No EGL and GLES on this machine (Mesa's libEGL.so.1 and libGLESv2.so.2, or ANGLE on Windows).");
        }

        var context = backend.CreateContext(Size, Size, new WebGlContextAttributes { Depth = depth, PreserveDrawingBuffer = true });
        Assert.NotNull(context);
        return context;
    }

    private static IWebGlObject Program(IWebGlContext gl, string vertex, string fragment)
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

        gl.BindAttribLocation(program, 0, "position");
        gl.LinkProgram(program);
        Assert.True(gl.GetProgramParameter(program, 0x8B82) is true, gl.GetProgramInfoLog(program));
        gl.UseProgram(program);
        return program!;
    }

    private static void Vertices(IWebGlContext gl, int size, params float[] values)
    {
        gl.BindBuffer(ArrayBuffer, gl.CreateBuffer());
        gl.BufferData(ArrayBuffer, values.SelectMany(BitConverter.GetBytes).ToArray(), StaticDraw);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, size, Float, false, 0, 0);
    }

    // RGBA of a pixel, row 0 at the bottom as GL counts.
    private static byte[] Pixel(IWebGlContext gl, int x, int y)
    {
        var pixel = new byte[4];
        gl.ReadPixels(x, y, 1, 1, Rgba, UnsignedByte, pixel, WebGlArrayType.Uint8);
        return pixel;
    }

    private const string FlatVertex = "attribute vec3 position; void main() { gl_Position = vec4(position, 1.0); }";
    private const string ColorFragment = "precision mediump float; uniform vec4 color; void main() { gl_FragColor = color; }";

    [Fact]
    public void Clear_fills_the_drawing_buffer()
    {
        using var gl = NewContext();

        gl.ClearColor(0, 0, 1, 1);
        gl.Clear(ColorBufferBit);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(gl, 3, 3));
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void A_triangle_covers_its_half_of_the_canvas()
    {
        using var gl = NewContext();
        var program = Program(gl, FlatVertex, ColorFragment);
        gl.Uniformf(gl.GetUniformLocation(program, "color"), 4, [1, 0, 0, 1]);
        Vertices(gl, 3, -1, -1, 0, 1, -1, 0, -1, 1, 0);

        gl.DrawArrays(Triangles, 0, 3);

        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(gl, 2, 2));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(gl, 13, 13));
        Assert.Equal(0, gl.GetError());
    }

    [Fact]
    public void A_textured_quad_shows_the_texture()
    {
        using var gl = NewContext();
        Program(gl, "attribute vec2 position; varying vec2 uv; void main() { uv = position * 0.5 + 0.5; gl_Position = vec4(position, 0.0, 1.0); }",
            "precision mediump float; uniform sampler2D image; varying vec2 uv; void main() { gl_FragColor = texture2D(image, uv); }");
        gl.BindTexture(Texture2D, gl.CreateTexture());
        gl.TexParameteri(Texture2D, TextureMinFilter, Nearest);
        gl.TexParameteri(Texture2D, TextureMagFilter, Nearest);
        // 2×2: bottom row red, green; top row blue, white.
        byte[] texels = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255];
        gl.TexImage2D(Texture2D, 0, Rgba, 2, 2, 0, Rgba, UnsignedByte, texels, true, WebGlArrayType.Uint8);
        Vertices(gl, 2, -1, -1, 1, -1, -1, 1, 1, 1);

        gl.DrawArrays(TriangleStrip, 0, 4);

        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(gl, 2, 2));
        Assert.Equal((byte[])[0, 255, 0, 255], Pixel(gl, 13, 2));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(gl, 2, 13));
        Assert.Equal((byte[])[255, 255, 255, 255], Pixel(gl, 13, 13));
    }

    [Fact]
    public void The_depth_test_keeps_the_nearer_triangle()
    {
        using var gl = NewContext();
        var program = Program(gl, FlatVertex, ColorFragment);
        var color = gl.GetUniformLocation(program, "color");
        gl.Enable(DepthTest);
        gl.Clear(ColorBufferBit | DepthBufferBit);

        // The near (z = -0.5) green quad first, then the far (z = 0.5) red one: green stays.
        Vertices(gl, 3, -1, -1, -0.5f, 1, -1, -0.5f, -1, 1, -0.5f, 1, 1, -0.5f);
        gl.Uniformf(color, 4, [0, 1, 0, 1]);
        gl.DrawArrays(TriangleStrip, 0, 4);
        Vertices(gl, 3, -1, -1, 0.5f, 1, -1, 0.5f, -1, 1, 0.5f, 1, 1, 0.5f);
        gl.Uniformf(color, 4, [1, 0, 0, 1]);
        gl.DrawArrays(TriangleStrip, 0, 4);

        Assert.Equal((byte[])[0, 255, 0, 255], Pixel(gl, 8, 8));
    }

    [Fact]
    public void Read_back_gives_readPixels_and_the_frame_bitmap_the_same_pixels()
    {
        using var gl = NewContext();
        gl.ClearColor(1, 0, 0, 1);
        gl.Clear(ColorBufferBit);
        gl.Enable(0x0C11);
        gl.Scissor(0, 0, 4, 4);
        gl.ClearColor(0, 1, 0, 1);
        gl.Clear(ColorBufferBit);

        // A read that reaches outside the buffer leaves those bytes alone.
        var block = Enumerable.Repeat((byte)7, 4 * 4 * 4).ToArray();
        gl.ReadPixels(-2, -2, 4, 4, Rgba, UnsignedByte, block, WebGlArrayType.Uint8);
        var bitmap = gl.Present();

        Assert.Equal((byte[])[7, 7, 7, 7], block[..4]);
        Assert.Equal((byte[])[0, 255, 0, 255], block[(2 * 16 + 8)..(2 * 16 + 12)]);
        Assert.NotNull(bitmap);
        var pixels = bitmap.Pixels.Span;
        // BGRA, top row first: the bottom-left corner is green, the top-left red.
        Assert.Equal((byte[])[0, 255, 0, 255], pixels.Slice((Size - 1) * bitmap.Stride, 4).ToArray());
        Assert.Equal((byte[])[0, 0, 255, 255], pixels[..4].ToArray());
    }
}
