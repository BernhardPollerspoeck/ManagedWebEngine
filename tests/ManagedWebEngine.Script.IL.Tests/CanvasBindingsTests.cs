using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGl.Tests;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The canvas APIs of the own engine (#1577) on the JavaScript shared with Jint: getContext('2d') over a recording bitmap,
/// WebGL 1 and 2 over the validation layer and the fake GL of the WebGL tests (the scripts and answers of Core's WebGL tests
/// on Jint), and navigator.gpu without a WebGPU backend.
/// </summary>
public sealed class CanvasBindingsTests
{
    private static string Run(string script, TestHost host, bool secure = false)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document, SecureContext = secure });
        var result = realm.Evaluate(new ScriptSource(script, "canvas.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    private static TestHost WebGlHost() => new()
    {
        WebGl = (attributes, webgl2) => new WebGlContext(new FakeGles(), 300, 150, attributes, () => { }, () => { }, webgl2),
    };

    [Fact]
    public void The_2D_context_draws_on_the_canvas_bitmap_with_its_state()
    {
        var surface = new RecordingSurface();
        var host = new TestHost { Canvas2D = surface };

        Assert.Equal("true|true|#ff0000|rgba(0, 0, 255, 0.502)|bold 20px serif|7|1,2,3,4|data:image/png;base64,iVBO|ImageData|TypeError", Run("""
            const c = document.createElement('canvas');
            const ctx = c.getContext('2d');
            console.log(ctx instanceof CanvasRenderingContext2D && ctx.canvas === c);
            console.log(ctx === c.getContext('2d') && c.getContext('webgl') === null);
            // 'inherit' looks for the closest [dir] ancestor, which needs the host's selector matching (not in the test host).
            ctx.direction = 'ltr';
            ctx.fillStyle = 'red';
            console.log(ctx.fillStyle);
            ctx.fillRect(1, 2, 3, 4);
            ctx.translate(10, 0);
            ctx.strokeStyle = 'rgba(0, 0, 255, 0.5)';
            console.log(ctx.strokeStyle);
            ctx.beginPath();
            ctx.moveTo(0, 0);
            ctx.lineTo(5, 5);
            ctx.stroke();
            ctx.font = 'bold 20px serif';
            console.log(ctx.font);
            ctx.fillText('hi', 1, 2);
            console.log(ctx.measureText('hi').width);
            console.log(Array.from(ctx.getImageData(0, 0, 1, 1).data).join(','));
            console.log(c.toDataURL().slice(0, 26));
            const data = new ImageData(new Uint8ClampedArray([9, 8, 7, 255]), 1, 1);
            console.log(Object.prototype.toString.call(data).slice(8, -1));
            ctx.putImageData(data, 2, 3);
            ctx.fill(new Path2D('M0 0 L1 1'));
            ctx.save();
            ctx.restore();
            try { ctx.drawImage({}, 0, 0); } catch (e) { console.log(e.name); }
            """, host));
        Assert.Equal(
        [
            "fill Rectangle 255,0,0 identity", "stroke MoveTo,LineTo 0,0,255 translate 10", "text hi 20 serif", "measure hi",
            "image 0,0,1,1", "put 1x1 at 2,3", "fill MoveTo,LineTo 255,0,0 translate 10", "save", "restore",
        ], surface.Calls);
        Assert.Contains("drawn canvas", host.Calls);
    }

    // drawImage takes a VideoFrame's pixels from the WebCodecs bindings (#1640), which are only in a secure context.
    [Fact]
    public void A_video_frame_is_drawn_and_a_closed_one_is_an_invalid_state()
    {
        var surface = new RecordingSurface();
        var host = new TestHost { Canvas2D = surface };

        Assert.Equal("InvalidStateError", Run("""
            const ctx = document.createElement('canvas').getContext('2d');
            ctx.direction = 'ltr';
            const frame = new VideoFrame(new Uint8Array([1, 2, 3, 255]), { format: 'RGBA', codedWidth: 1, codedHeight: 1, timestamp: 0 });
            ctx.drawImage(frame, 0, 0);
            frame.close();
            try { ctx.drawImage(frame, 0, 0); } catch (e) { console.log(e.name); }
            """, host, secure: true));
        Assert.Equal(["draw image"], surface.Calls);
    }

    [Fact]
    public void WebGL_calls_reach_the_validation_layer_and_its_errors_reach_the_script()
    {
        Assert.Equal("true true true 300 true 4 5126 true false true 0 true true true 24 false [object WEBGL_lose_context]", Run("""
            const c = document.createElement('canvas');
            const gl = c.getContext('webgl', { preserveDrawingBuffer: true });
            const other = document.createElement('canvas').getContext('experimental-webgl');
            const r = [gl instanceof WebGLRenderingContext, gl === c.getContext('webgl'), c.getContext('2d') === null,
              gl.drawingBufferWidth, gl.getContextAttributes().preserveDrawingBuffer, gl.TRIANGLES, WebGLRenderingContext.FLOAT];
            const buffer = gl.createBuffer();
            r.push(buffer instanceof WebGLBuffer, gl.isBuffer(buffer));
            gl.bindBuffer(0x1234, buffer);
            r.push(gl.getError() === gl.INVALID_ENUM, gl.getError());
            gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
            r.push(gl.getParameter(gl.ARRAY_BUFFER_BINDING) === buffer, gl.isBuffer(buffer));
            other.bindBuffer(other.ARRAY_BUFFER, buffer);
            r.push(other.getError() === other.INVALID_OPERATION);
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([0, 0, 1, 0, 0, 1]), gl.STATIC_DRAW);
            r.push(gl.getBufferParameter(gl.ARRAY_BUFFER, gl.BUFFER_SIZE));
            const shader = gl.createShader(gl.VERTEX_SHADER);
            gl.shaderSource(shader, 'attribute vec4 webgl_p; void main() { gl_Position = webgl_p; }');
            gl.compileShader(shader);
            r.push(gl.getShaderParameter(shader, gl.COMPILE_STATUS), String(gl.getExtension('webgl_lose_context')));
            console.log(r.join(' '));
            """, WebGlHost()));
    }

    [Fact]
    public void WebGL2_context_has_its_interface_objects_and_validation()
    {
        Assert.Equal("true true true true true 35345 4 true true true true true true true true 3 true true null true 0", Run("""
            const c = document.createElement('canvas');
            const gl = c.getContext('webgl2');
            const r = [gl instanceof WebGL2RenderingContext, !(gl instanceof WebGLRenderingContext), c.getContext('webgl') === null,
              gl === c.getContext('webgl2'), document.createElement('canvas').getContext('webgl') instanceof WebGLRenderingContext,
              WebGL2RenderingContext.UNIFORM_BUFFER, gl.TRIANGLES];
            const vao = gl.createVertexArray();
            gl.bindVertexArray(vao);
            r.push(vao instanceof WebGLVertexArrayObject, gl.isVertexArray(vao), gl.getParameter(gl.VERTEX_ARRAY_BINDING) === vao);
            r.push(gl.createSampler() instanceof WebGLSampler, gl.createQuery() instanceof WebGLQuery,
              gl.createTransformFeedback() instanceof WebGLTransformFeedback, gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0) instanceof WebGLSync);
            const indices = gl.createBuffer();
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, indices);
            gl.bindBuffer(gl.ARRAY_BUFFER, indices);
            r.push(gl.getError() === gl.INVALID_OPERATION);
            const b = gl.createBuffer();
            gl.bindBuffer(gl.COPY_READ_BUFFER, b);
            gl.bufferData(gl.COPY_READ_BUFFER, new Uint8Array([1, 2, 3, 4, 5, 6]), gl.STATIC_DRAW, 2, 3);
            r.push(gl.getBufferParameter(gl.COPY_READ_BUFFER, gl.BUFFER_SIZE), gl.getParameter(gl.VERSION).startsWith('WebGL 2.0'));
            gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, 0);
            r.push(gl.getError() === gl.INVALID_OPERATION, String(gl.getExtension('ANGLE_instanced_arrays')));
            gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, 0);
            r.push(gl.getError() === gl.INVALID_OPERATION);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, 1, 1, 0, gl.RED, gl.UNSIGNED_BYTE, new ImageData(new Uint8ClampedArray([9, 8, 7, 255]), 1, 1));
            gl.bindTexture(gl.TEXTURE_3D, gl.createTexture());
            gl.texImage3D(gl.TEXTURE_3D, 0, gl.RGBA8, 1, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new ImageData(1, 1));
            r.push(gl.getError());
            console.log(r.join(' '));
            """, WebGlHost()));
    }

    [Fact]
    public void Without_backends_the_contexts_are_null_and_navigator_gpu_finds_no_adapter()
    {
        Assert.Equal("null null null null|true|bgra8unorm|function|null", Run("""
            const c = document.createElement('canvas');
            console.log([c.getContext('2d'), c.getContext('webgl'), c.getContext('webgl2'), c.getContext('webgpu')].map(String).join(' '));
            console.log(navigator.gpu instanceof GPU);
            console.log(navigator.gpu.getPreferredCanvasFormat());
            console.log(typeof GPUDevice);
            navigator.gpu.requestAdapter().then((adapter) => console.log(String(adapter)));
            """, new TestHost()));
    }

    /// <summary>A 2D bitmap that records the calls of the bindings, with the state they pass.</summary>
    private sealed class RecordingSurface : ICanvas2DSurface
    {
        public List<string> Calls { get; } = [];

        public int Width => 300;

        public int Height => 150;

        public void Save() => Calls.Add("save");

        public void Restore() => Calls.Add("restore");

        public void Reset() => Calls.Add("reset");

        public void Fill(CanvasPath path, CanvasFillRule rule, CanvasDrawState state) =>
            Calls.Add($"fill {Commands(path)} {Style(state)} {Transform(state.Transform)}");

        public void Stroke(CanvasPath path, CanvasDrawState state) =>
            Calls.Add($"stroke {Commands(path)} {Style(state)} {Transform(state.Transform)}");

        public void Clip(CanvasPath path, CanvasFillRule rule, Matrix2D transform) => Calls.Add("clip");

        public void ClearRect(Rect rect, Matrix2D transform) => Calls.Add("clear");

        public void DrawText(string text, float x, float y, float? maxWidth, bool stroke, CanvasDrawState state) =>
            Calls.Add($"text {text} {state.Font.SizePx} {string.Join(",", state.Font.Families)}");

        public CanvasTextMetrics MeasureText(string text, CanvasDrawState state)
        {
            Calls.Add("measure " + text);
            return new CanvasTextMetrics(7, 0, 7, 8, 2, 6, 1, 8, 2, 6, 0, -2);
        }

        public void DrawImage(Bitmap image, Rect source, Rect destination, CanvasDrawState state) => Calls.Add("draw image");

        public byte[] GetImageData(int x, int y, int width, int height)
        {
            Calls.Add($"image {x},{y},{width},{height}");
            return [1, 2, 3, 4];
        }

        public void PutImageData(ReadOnlySpan<byte> rgba, int width, int height, int dx, int dy, PixelRect dirty) =>
            Calls.Add($"put {width}x{height} at {dx},{dy}");

        public Bitmap Snapshot() => new(1, 1, 4, new byte[4]);

        public byte[] EncodePng() => [0x89, 0x50, 0x4E, 0x47];

        public bool IsPointInPath(CanvasPath path, float x, float y, CanvasFillRule rule, Matrix2D transform) => false;

        public bool IsPointInStroke(CanvasPath path, float x, float y, CanvasDrawState state) => false;

        public void Dispose()
        {
        }

        private static string Commands(CanvasPath path) =>
            string.Join(",", path.Commands.Select(c => c.GetType().Name.Replace("Canvas", "", StringComparison.Ordinal)));

        private static string Style(CanvasDrawState state) =>
            state.Style is CanvasColor { Color: var c } ? $"{c.R},{c.G},{c.B}" : "other";

        private static string Transform(Matrix2D m) =>
            m == Matrix2D.Identity ? "identity" : FormattableString.Invariant($"translate {m.E}");
    }
}
