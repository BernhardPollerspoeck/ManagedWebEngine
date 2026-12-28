using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The WebGPU bindings (#1219) over a test double of the GPU contract, through the real stack (Core, paint) on both script
/// engines, Jint and the own engine Script.IL (#1577): no GPU needed. The contract itself is tested against wgpu in the
/// contract tests.
/// </summary>
public sealed class GpuTests
{
    private const int Width = 200;
    private const int Height = 100;
    private static readonly PageId Page = new(1);

    private const string Html = """
        <!DOCTYPE html><style>body{margin:0}canvas{display:block}</style>
        <canvas id="c" width="100" height="50"></canvas><p id="after">before</p>
        <script>
          window.adapterResult = navigator.gpu.requestAdapter().then((adapter) => {
            document.getElementById('after').textContent = 'went on';
            return adapter === null ? 'null' : adapter.info.device;
          });
        </script>
        """;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Without_an_adapter_requestAdapter_resolves_to_null_and_the_page_goes_on(string engine)
    {
        await using var session = await Session.OpenAsync(new FakeGpu(hasAdapter: false), engine);

        var answer = await session.EvaluateAsync("window.adapterResult.then((r) => r + ' ' + document.getElementById('after').textContent)");

        Assert.Equal("\"null went on\"", answer);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Device_calls_pass_through_with_their_descriptors_data_and_error_scopes(string engine)
    {
        var gpu = new FakeGpu(hasAdapter: true);
        await using var session = await Session.OpenAsync(gpu, engine);

        var answer = await session.EvaluateAsync("""
            (async () => {
              const adapter = await navigator.gpu.requestAdapter();
              const device = await adapter.requestDevice();
              const buffer = device.createBuffer({ size: 8, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.VERTEX });
              device.queue.writeBuffer(buffer, 0, new Float32Array([1, 2]));
              device.pushErrorScope('validation');
              const error = await device.popErrorScope();
              let thrown = '';
              try { device.createTexture({ size: [1, 1], format: 'no-such-format', usage: 0 }); } catch (e) { thrown = e.constructor.name; }
              return [adapter.info.device, navigator.gpu.getPreferredCanvasFormat(), buffer.size, error.constructor.name, error.message, thrown].join('|');
            })()
            """);

        Assert.Equal("\"Fake GPU|bgra8unorm|8|GPUValidationError|scope error|TypeError\"", answer);
        var created = Assert.Single(gpu.Device!.Buffers);
        Assert.Equal((8ul, GpuBufferUsage.CopyDst | GpuBufferUsage.Vertex), (created.Size, created.Usage));
        Assert.Equal(new byte[] { 0, 0, 128, 63, 0, 0, 0, 64 }, gpu.Device.Written);
        Assert.False(gpu.Device.Disposed);

        // Leaving the page releases its device with its realm.
        await session.NavigateAsync("data:text/html,<p>next</p>");

        Assert.True(gpu.Device.Disposed);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_canvas_with_a_webgpu_context_shows_its_presented_frame_follows_its_size_and_has_no_2d_context(string engine)
    {
        var gpu = new FakeGpu(hasAdapter: true);
        await using var session = await Session.OpenAsync(gpu, engine);

        var answer = await session.EvaluateAsync("""
            (async () => {
              const adapter = await navigator.gpu.requestAdapter();
              const device = await adapter.requestDevice();
              const canvas = document.getElementById('c');
              const context = canvas.getContext('webgpu');
              context.configure({ device, format: 'bgra8unorm' });
              const texture = context.getCurrentTexture();
              return [context === canvas.getContext('webgpu'), canvas.getContext('2d'), texture.width, texture.height].join('|');
            })()
            """);
        // Resized after the context was made: the next current texture has the new size.
        var resized = await session.EvaluateAsync("""
            (() => {
              const canvas = document.getElementById('c');
              canvas.width = 80;
              canvas.getContext('webgpu').getCurrentTexture();
              return 'ok';
            })()
            """);
        Assert.Equal("\"true||100|50\"", answer);
        Assert.Equal("\"ok\"", resized);
        Assert.Equal((80, 50), (gpu.Context!.Width, gpu.Context.Height));
        // The fake presents lime (BGRA 0, 255, 0, 255) of the canvas's size at its place: 80 pixels wide after the resize.
        var frame = await session.FrameAsync(pixels => Pixel(pixels, 79, 49) is [0, 255, 0, 255] && Pixel(pixels, 90, 25) is not [0, 255, 0, 255]);
        Assert.Equal((byte[])[0, 255, 0, 255], Pixel(frame, 0, 0));
    }

    private static byte[] Pixel(byte[] bgra, int x, int y) => bgra.AsSpan((y * Width + x) * 4, 4).ToArray();

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private readonly CancellationTokenSource _timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private long _requests;
        private byte[]? _lastFrame;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _timeout.CancelAfter(TimeSpan.FromSeconds(30));
            _messages = connection.ReadMessagesAsync(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        }

        public static async Task<Session> OpenAsync(IGpu gpu, string engine)
        {
            var services = Services(gpu);
            if (engine == "il")
            {
                services = services with { Script = new ILScriptEngine() };
            }

            var session = new Session(InProcessEngine.Start(services));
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

        /// <summary>Navigates the page and returns once the new document is complete.</summary>
        public async Task NavigateAsync(string url)
        {
            await SendAsync(new Navigate(Page, new NavigationId(2), url));
            while (await _messages.MoveNextAsync())
            {
                switch (_messages.Current)
                {
                    case LoadStateChanged { State: LoadState.Complete } changed when changed.Navigation == new NavigationId(2):
                        return;
                    case FrameReady frame:
                        await SendAsync(new FrameAck(Page, frame.FrameId));
                        break;
                }
            }

            throw new InvalidOperationException("The engine ended before the navigation.");
        }

        /// <summary>The JSON of the awaited result of the expression.</summary>
        public async Task<string?> EvaluateAsync(string expression)
        {
            var id = ++_requests;
            await SendAsync(new EvaluateScript(Page, id, expression, true, true, null));
            while (await _messages.MoveNextAsync())
            {
                switch (_messages.Current)
                {
                    case ScriptEvaluated answer when answer.RequestId == id:
                        return answer.Exception is { } exception ? "exception: " + exception.Text : answer.Result?.Json;
                    case FrameReady frame:
                        // A frame may come before the answer: kept for FrameAsync.
                        _lastFrame = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                        await SendAsync(new FrameAck(Page, frame.FrameId));
                        break;
                }
            }

            throw new InvalidOperationException("The engine ended before the answer.");
        }

        /// <summary>The last frame received, or the next one, that matches.</summary>
        public async Task<byte[]> FrameAsync(Func<byte[], bool> matches)
        {
            if (_lastFrame is { } last && matches(last))
            {
                return last;
            }

            while (await _messages.MoveNextAsync())
            {
                if (_messages.Current is FrameReady frame)
                {
                    var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                    if (matches(pixels))
                    {
                        return pixels;
                    }
                }
            }

            throw new InvalidOperationException("The engine ended before the frame.");
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
            _timeout.Dispose();
        }
    }

    private static EngineServices Services(IGpu gpu, string engine)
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
            Layout = services => new LayoutEngine(services),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = paint,
            Compositor = new LayerCompositor(paint),
            Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
            Gpu = gpu,
        };
    }

    // ---- the test double of the GPU contract ----

    private sealed class FakeGpu(bool hasAdapter) : IGpu, IGpuAdapter
    {
        public FakeDevice? Device { get; private set; }

        public FakeCanvasContext? Context { get; private set; }

        public string PreferredCanvasFormat => "bgra8unorm";

        public GpuAdapterInfo Info => new("Fake", "", "Fake GPU", "");

        public bool IsFallbackAdapter => true;

        public IReadOnlyDictionary<string, double> Limits => new Dictionary<string, double> { ["maxBindGroups"] = 4 };

        public IGpuAdapter? RequestAdapter(GpuRequestAdapterOptions options) => hasAdapter ? this : null;

        public IGpuCanvasContext CreateCanvasContext(int width, int height) => Context = new FakeCanvasContext(width, height);

        public IGpuDevice RequestDevice(string? label = null) => Device = new FakeDevice();

        public void Dispose()
        {
        }
    }

    private sealed class FakeDevice : IGpuDevice, IGpuQueue
    {
        public List<FakeBuffer> Buffers { get; } = [];

        public byte[] Written { get; private set; } = [];

        public IGpuQueue Queue => this;

        public IReadOnlyDictionary<string, double> Limits => new Dictionary<string, double>();

        public event Action<GpuError>? UncapturedError
        {
            add { }
            remove { }
        }

        public event Action<string, string>? Lost
        {
            add { }
            remove { }
        }

        public IGpuBuffer CreateBuffer(GpuBufferDescriptor descriptor)
        {
            var buffer = new FakeBuffer(descriptor.Size, descriptor.Usage);
            Buffers.Add(buffer);
            return buffer;
        }

        public IGpuTexture CreateTexture(GpuTextureDescriptor descriptor) => descriptor.Format == "no-such-format"
            ? throw new ArgumentException("'no-such-format' is not a valid value for GPUTextureFormat.")
            : new FakeTexture(descriptor.Size);

        public IGpuSampler CreateSampler(GpuSamplerDescriptor descriptor) => new FakeObject();

        public IGpuShaderModule CreateShaderModule(string code, string? label = null) => new FakeObject();

        public IGpuBindGroupLayout CreateBindGroupLayout(IReadOnlyList<GpuBindGroupLayoutEntry> entries, string? label = null) => new FakeObject();

        public IGpuPipelineLayout CreatePipelineLayout(IReadOnlyList<IGpuBindGroupLayout> bindGroupLayouts, string? label = null) => new FakeObject();

        public IGpuBindGroup CreateBindGroup(IGpuBindGroupLayout layout, IReadOnlyList<GpuBindGroupEntry> entries, string? label = null) => new FakeObject();

        public IGpuRenderPipeline CreateRenderPipeline(GpuRenderPipelineDescriptor descriptor) => throw new NotSupportedException();

        public IGpuComputePipeline CreateComputePipeline(GpuComputePipelineDescriptor descriptor) => throw new NotSupportedException();

        public IGpuCommandEncoder CreateCommandEncoder(string? label = null) => throw new NotSupportedException();

        public void PushErrorScope(string filter)
        {
        }

        public GpuError? PopErrorScope() => new("validation", "scope error");

        public void Destroy()
        {
        }

        public void Submit(IReadOnlyList<IGpuCommandBuffer> commandBuffers)
        {
        }

        public void WriteBuffer(IGpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data) => Written = data.ToArray();

        public void WriteTexture(GpuImageCopyTexture destination, ReadOnlySpan<byte> data, GpuTextureDataLayout layout, GpuExtent3D size)
        {
        }

        public void WaitIdle()
        {
        }

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeBuffer(ulong size, uint usage) : IGpuBuffer
    {
        public ulong Size => size;

        public uint Usage => usage;

        public bool Map(uint mode, ulong offset, ulong size) => true;

        public byte[] ReadMapped(ulong offset, ulong size) => new byte[size];

        public void WriteMapped(ulong offset, ReadOnlySpan<byte> data)
        {
        }

        public void Unmap()
        {
        }

        public void Destroy()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeTexture(GpuExtent3D size) : IGpuTexture
    {
        public GpuExtent3D Size => size;

        public string Format => "bgra8unorm";

        public uint Usage => GpuTextureUsage.RenderAttachment;

        public string Dimension => "2d";

        public uint MipLevelCount => 1;

        public uint SampleCount => 1;

        public IGpuTextureView CreateView(GpuTextureViewDescriptor? descriptor = null) => new FakeObject();

        public void Destroy()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeObject : IGpuSampler, IGpuShaderModule, IGpuBindGroupLayout, IGpuPipelineLayout, IGpuBindGroup, IGpuTextureView
    {
        public void Dispose()
        {
        }
    }

    // Presents a lime frame of its size after every getCurrentTexture().
    private sealed class FakeCanvasContext(int width, int height) : IGpuCanvasContext
    {
        private FakeTexture? _current;

        public int Width { get; private set; } = width;

        public int Height { get; private set; } = height;

        public void Resize(int width, int height)
        {
            (Width, Height) = (width, height);
            _current = null;
        }

        public void Configure(IGpuDevice device, string format, uint usage, string alphaMode)
        {
        }

        public void Unconfigure()
        {
        }

        public IGpuTexture GetCurrentTexture() => _current ??= new FakeTexture(new GpuExtent3D((uint)Width, (uint)Height));

        public Bitmap? Present()
        {
            if (_current is null)
            {
                return null;
            }

            _current = null;
            var (width, height) = (Width, Height);
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)0, (byte)255, (byte)0, (byte)255);
            }

            return new Bitmap(width, height, width * 4, pixels);
        }

        public void Dispose()
        {
        }
    }
}
