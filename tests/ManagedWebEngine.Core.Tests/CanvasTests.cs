using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGl.Tests;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The canvas element through the real stack (#1200): its bitmap painted as an image, and frames without layout; the script
/// tests on both engines, Jint and the own engine Script.IL (#1577).
/// </summary>
public sealed class CanvasTests
{
    private const int Width = 200;
    private const int Height = 100;
    private static readonly PageId Page = new(1);

    // Canvas a is drawn while the page parses; canvas b gets its context only when the test asks, after the page's last layout.
    private const string Html = """
        <!DOCTYPE html><style>body{margin:0}canvas{display:block}</style>
        <canvas id="a" width="100" height="50">fallback text</canvas><canvas id="b" width="100" height="50"></canvas>
        <script>
          const a = document.getElementById('a').getContext('2d');
          a.fillStyle = 'red';
          a.fillRect(0, 0, 100, 50);
        </script>
        """;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_canvas_whose_context_comes_after_the_layout_shows_and_its_timer_animation_renders_without_layout(string engine)
    {
        var layout = new CountingLayout();
        await using var session = await Session.OpenAsync(layout, engine: engine);

        // The first drawing of canvas b, after the last layout, then an animation step from a timer.
        await session.SendAsync(new EvaluateScript(Page, 1, """
            const b = document.getElementById('b').getContext('2d');
            b.fillStyle = 'lime';
            b.fillRect(0, 0, 100, 50);
            setTimeout(() => { b.fillStyle = 'blue'; b.fillRect(0, 0, 100, 50); }, 0);
            """, true, false, null));
        // BGRA: lime, then blue in canvas b; canvas a keeps its red, scaled 1:1, and no fallback content shows.
        var (lime, layoutsAtLime) = await session.FrameAsync(pixels => Pixel(pixels, 50, 75) is [0, 255, 0, 255]);
        var (blue, layoutsAtBlue) = await session.FrameAsync(pixels => Pixel(pixels, 50, 75) is [255, 0, 0, 255]);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(lime, 50, 25));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(lime, 150, 25));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(blue, 50, 25));
        Assert.Equal(layoutsAtLime, layoutsAtBlue);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task An_image_bitmap_of_a_canvas_draws_its_pixels(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), engine: engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
            createImageBitmap(document.getElementById('a'), 10, 10, 4, 4).then((bitmap) => {
              const c = document.createElement('canvas');
              c.width = 8;
              c.height = 8;
              const ctx = c.getContext('2d');
              ctx.drawImage(bitmap, 2, 2);
              return [bitmap.width, Array.from(ctx.getImageData(3, 3, 1, 1).data).join(','), Array.from(ctx.getImageData(7, 7, 1, 1).data).join(',')].join(' ');
            })
            """, true, true, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"4 255,0,0,255 0,0,0,0\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task The_2D_context_draws_paths_gradients_text_and_image_data_alike_on_both_engines(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), engine: engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const c = document.createElement('canvas');
            c.width = 20;
            c.height = 20;
            const ctx = c.getContext('2d');
            const r = [ctx instanceof CanvasRenderingContext2D, ctx === c.getContext('2d'), ctx.canvas === c, String(c.getContext('bogus'))];
            const path = new Path2D();
            path.rect(0, 0, 10, 10);
            ctx.fillStyle = '#00ff00';
            ctx.fill(path);
            r.push(ctx.fillStyle, Array.from(ctx.getImageData(5, 5, 1, 1).data).join(','), ctx.isPointInPath(path, 5, 5), ctx.isPointInPath(path, 15, 15));
            const gradient = ctx.createLinearGradient(10, 0, 20, 0);
            gradient.addColorStop(0, 'blue');
            gradient.addColorStop(1, 'blue');
            ctx.fillStyle = gradient;
            ctx.save();
            ctx.translate(10, 0);
            ctx.fillRect(0, 0, 10, 10);
            ctx.restore();
            r.push(Array.from(ctx.getImageData(15, 5, 1, 1).data).join(','), ctx.getTransform().e);
            ctx.font = 'bold 20px sans-serif';
            r.push(ctx.font, ctx.measureText('Hello').width > 0);
            const data = ctx.createImageData(2, 2);
            data.data.fill(255);
            ctx.putImageData(data, 0, 18);
            r.push(Array.from(ctx.getImageData(1, 19, 1, 1).data).join(','), data instanceof ImageData);
            ctx.beginPath();
            ctx.arc(15, 15, 3, 0, Math.PI * 2);
            ctx.strokeStyle = 'rgba(255, 0, 0, 0.5)';
            ctx.stroke();
            r.push(ctx.strokeStyle, c.toDataURL().startsWith('data:image/png;base64,'), document.createElement('canvas').getContext('2d').createPattern(c, 'repeat') instanceof CanvasPattern);
            r.join(' ')
            """, true, false, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"true true true null #00ff00 0,255,0,255 true false 0,0,255,255 0 bold 20px sans-serif true 255,255,255,255 true rgba(255, 0, 0, 0.502) true true\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Gradients_patterns_and_hit_tests_draw_and_answer_on_the_bitmap(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), engine: engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
            createImageBitmap(new ImageData(new Uint8ClampedArray([0, 0, 255, 255]), 1, 1)).then((tile) => {
              const c = document.createElement('canvas');
              c.width = 20;
              c.height = 10;
              const ctx = c.getContext('2d');
              const gradient = ctx.createLinearGradient(0, 0, 10, 0);
              gradient.addColorStop(0, 'red');
              gradient.addColorStop(1, 'red');
              ctx.fillStyle = gradient;
              ctx.fillRect(0, 0, 10, 10);
              ctx.fillStyle = ctx.createPattern(tile, 'repeat');
              ctx.fillRect(10, 0, 10, 10);
              const at = (x, y) => Array.from(ctx.getImageData(x, y, 1, 1).data).join(',');
              ctx.beginPath();
              ctx.rect(0, 0, 5, 5);
              ctx.lineWidth = 2;
              return [at(5, 5), at(15, 5), ctx.isPointInPath(2, 2), ctx.isPointInPath(8, 8), ctx.isPointInStroke(5, 2),
                ctx.isPointInStroke(2, 2)].join(' ');
            })
            """, true, true, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"255,0,0,255 0,0,255,255 true false true false\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Without_a_WebGL_backend_getContext_webgl_returns_null_and_the_canvas_keeps_its_2D_context(string engine)
    {
        // The services of this session have no WebGL backend, as on a machine without EGL and GLES (#1220).
        await using var session = await Session.OpenAsync(new CountingLayout(), engine: engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const c = document.createElement('canvas');
            [String(c.getContext('webgl')), String(c.getContext('experimental-webgl')), typeof WebGLRenderingContext, c.getContext('2d') !== null].join(' ')
            """, true, false, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"null null function true\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task WebGL_calls_reach_the_validation_layer_and_its_errors_reach_the_script(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), new FakeWebGlBackend(), engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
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
            r.join(' ')
            """, true, false, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"true true true 300 true 4 5126 true false true 0 true true true 24 false [object WEBGL_lose_context]\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task WebGL2_context_has_its_interface_objects_and_validation(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), new FakeWebGlBackend(), engine);

        await session.SendAsync(new EvaluateScript(Page, 1, """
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
            r.join(' ')
            """, true, false, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"true true true true true 35345 4 true true true true true true true true 3 true true null true 0\"", answer.Result?.Json);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_page_keeps_at_most_16_WebGL_contexts_and_the_oldest_is_lost(string engine)
    {
        await using var session = await Session.OpenAsync(new CountingLayout(), new FakeWebGlBackend(), engine);

        // Feature detection on throwaway canvases, as libraries do it.
        await session.SendAsync(new EvaluateScript(Page, 1, """
            const contexts = [];
            for (let i = 0; i < 17; i++) contexts.push(document.createElement('canvas').getContext('webgl'));
            [contexts[0].isContextLost(), contexts[0].createBuffer(), contexts[1].isContextLost(), contexts[16].isContextLost()].join(' ')
            """, true, false, null));
        var answer = await session.AnswerAsync(1);

        Assert.Null(answer.Exception);
        Assert.Equal("\"true  false false\"", answer.Result?.Json);
    }

    // The real validation layer over the fake GL of the WebGL tests: no driver, but every check and binding runs.
    private sealed class FakeWebGlBackend : IWebGlBackend
    {
        public IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes) =>
            new WebGlContext(new FakeGles(), width, height, attributes, () => { }, () => { });

        public IWebGl2Context? CreateContext2(int width, int height, WebGlContextAttributes attributes) =>
            new WebGlContext(new FakeGles(), width, height, attributes, () => { }, () => { }, webgl2: true);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private readonly CountingLayout _layout;

        // A frame or answer that never comes fails the test instead of hanging it.
        private readonly CancellationTokenSource _timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        private Session(IEngineConnection connection, CountingLayout layout)
        {
            _connection = connection;
            _layout = layout;
            _timeout.CancelAfter(TimeSpan.FromSeconds(30));
            _messages = connection.ReadMessagesAsync(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        }

        /// <summary>The page loaded, its frame after load state Complete received and acknowledged: from here on the page is idle.</summary>
        public static async Task<Session> OpenAsync(CountingLayout layout, IWebGlBackend? webGl = null, string engine = "jint")
        {
            var services = Services(layout) with { WebGl = webGl };
            if (engine == "il")
            {
                services = services with { Script = new ILScriptEngine() };
            }

            var session = new Session(InProcessEngine.Start(services), layout);
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(Html)));
            var complete = false;
            while (await session._messages.MoveNextAsync())
            {
                switch (session._messages.Current)
                {
                    case LoadStateChanged { State: LoadState.Complete }:
                        complete = true;
                        break;
                    case FrameReady frame:
                        await session.SendAsync(new FrameAck(Page, frame.FrameId));
                        if (complete)
                        {
                            return session;
                        }

                        break;
                }
            }

            throw new InvalidOperationException("The engine ended before the page loaded.");
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>The pixels of the next frame that matches, and the layouts counted when it arrived; every frame is acknowledged.</summary>
        public async Task<(byte[] Pixels, int Layouts)> FrameAsync(Func<byte[], bool> matches)
        {
            while (await _messages.MoveNextAsync())
            {
                if (_messages.Current is FrameReady frame)
                {
                    var layouts = _layout.Count;
                    var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                    if (matches(pixels))
                    {
                        return (pixels, layouts);
                    }
                }
            }

            throw new InvalidOperationException("The engine ended before the frame.");
        }

        public async Task<ScriptEvaluated> AnswerAsync(long requestId)
        {
            while (await _messages.MoveNextAsync())
            {
                switch (_messages.Current)
                {
                    case ScriptEvaluated answer when answer.RequestId == requestId:
                        return answer;
                    case FrameReady frame:
                        await SendAsync(new FrameAck(Page, frame.FrameId));
                        break;
                }
            }

            throw new InvalidOperationException("The engine ended before the answer.");
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
            _timeout.Dispose();
        }
    }

    private static byte[] Pixel(byte[] bgra, int x, int y) => bgra.AsSpan((y * Width + x) * 4, 4).ToArray();

    private static EngineServices Services(CountingLayout layout, string engine)
    {
        var paint = new SkiaPaintBackend();
        return Fakes.Services() with
        {
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            BidiResolver = new UnicodeBidiResolver(),
            Layout = services => layout.Wrap(new LayoutEngine(services)),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = paint,
            Compositor = new LayerCompositor(paint),
            Canvas = new SkiaCanvas2DBackend(),
            Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
        };
    }

    // Counts the layouts of the page's documents (the engine thread writes, the test reads after a message of that thread).
    internal sealed class CountingLayout
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public ILayoutEngine Wrap(ILayoutEngine inner) => new Counting(this, inner);

        private sealed class Counting(CountingLayout owner, ILayoutEngine inner) : ILayoutEngine
        {
            public FragmentTree Layout(Document document, in LayoutEnvironment environment)
            {
                Interlocked.Increment(ref owner._count);
                return inner.Layout(document, environment);
            }

            public Node? HitTest(FragmentTree fragments, Point pointCssPx) => inner.HitTest(fragments, pointCssPx);

            public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx) => inner.HitTest(fragments, pointCssPx, scrollCssPx);

            public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx, IReadOnlyDictionary<Node, Point>? scrollOffsets) =>
                inner.HitTest(fragments, pointCssPx, scrollCssPx, scrollOffsets);

            public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => inner.HitTestText(fragments, pointCssPx);

            public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => inner.GetSelectionRects(fragments, range);
        }
    }
}
