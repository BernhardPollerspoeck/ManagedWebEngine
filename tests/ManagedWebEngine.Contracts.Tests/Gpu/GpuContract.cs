using ManagedWebEngine.Gpu;
using ManagedWebEngine.Gpu.WebGpu;

namespace ManagedWebEngine.Contracts.Tests.Gpu;

/// <summary>
/// The contract of <see cref="IGpu"/> against a real adapter: each test renders or computes on the GPU and reads the result
/// back. These tests need a GPU driver (a Vulkan driver such as Mesa's lavapipe, or GL such as llvmpipe); where the machine
/// has none, tests/run-autotest.sh leaves the derived classes out by name and report.md says why.
/// </summary>
public abstract class GpuContract : IDisposable
{
    private readonly IGpu _gpu;
    private readonly IGpuAdapter _adapter;

    protected GpuContract()
    {
        _gpu = CreateGpu();
        _adapter = _gpu.RequestAdapter(new GpuRequestAdapterOptions())
            ?? throw new InvalidOperationException("No GPU adapter: this machine needs a Vulkan or GL driver for the GPU contract tests.");
        Device = _adapter.RequestDevice("contract");
    }

    protected IGpuDevice Device { get; }

    protected abstract IGpu CreateGpu();

    [Fact]
    public void Clearing_a_texture_gives_the_clear_colour()
    {
        using var texture = RenderTarget(4, 4);
        using var view = texture.CreateView();
        using var encoder = Device.CreateCommandEncoder();
        encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(1, 0, 0, 1), "clear", "store")]))
            .End();
        Device.Queue.Submit([encoder.Finish()]);

        var pixels = ReadTexture(texture);

        Assert.All(Enumerable.Range(0, 16), i => Assert.Equal([255, 0, 0, 255], pixels.AsSpan(i * 4, 4).ToArray()));
    }

    [Fact]
    public void A_triangle_pipeline_draws_inside_the_triangle_only()
    {
        const string shader = """
            @vertex fn vs(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
              var p = array<vec2f, 3>(vec2f(-1.0, -1.0), vec2f(1.0, -1.0), vec2f(-1.0, 1.0));
              return vec4f(p[i], 0.0, 1.0);
            }
            @fragment fn fs() -> @location(0) vec4f { return vec4f(0.0, 1.0, 0.0, 1.0); }
            """;
        using var module = Device.CreateShaderModule(shader);
        using var pipeline = Device.CreateRenderPipeline(new GpuRenderPipelineDescriptor(null, new GpuVertexState(module, "vs", []))
        {
            Fragment = new GpuFragmentState(module, "fs", [new GpuColorTargetState("rgba8unorm")]),
        });
        using var texture = RenderTarget(8, 8);
        using var view = texture.CreateView();
        using var encoder = Device.CreateCommandEncoder();
        var pass = encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(0, 0, 0, 1), "clear", "store")]));
        pass.SetPipeline(pipeline);
        pass.Draw(3);
        pass.End();
        Device.Queue.Submit([encoder.Finish()]);

        var pixels = ReadTexture(texture);

        // The triangle covers the lower left half (y up in clip space, rows top down in the texture).
        Assert.Equal([0, 255, 0, 255], Pixel(pixels, 8, 1, 6));
        Assert.Equal([0, 0, 0, 255], Pixel(pixels, 8, 6, 1));
    }

    [Fact]
    public void A_compute_shader_writes_a_storage_buffer()
    {
        const string shader = """
            @group(0) @binding(0) var<storage, read_write> data: array<u32>;
            @compute @workgroup_size(4) fn main(@builtin(global_invocation_id) id: vec3u) { data[id.x] = id.x * id.x + 1u; }
            """;
        using var module = Device.CreateShaderModule(shader);
        using var pipeline = Device.CreateComputePipeline(new GpuComputePipelineDescriptor(null, module, "main"));
        using var storage = Device.CreateBuffer(new GpuBufferDescriptor(32, GpuBufferUsage.Storage | GpuBufferUsage.CopySrc));
        using var readback = Device.CreateBuffer(new GpuBufferDescriptor(32, GpuBufferUsage.MapRead | GpuBufferUsage.CopyDst));
        using var layout = pipeline.GetBindGroupLayout(0);
        using var group = Device.CreateBindGroup(layout, [new GpuBindGroupEntry(0) { Buffer = storage }]);
        using var encoder = Device.CreateCommandEncoder();
        var pass = encoder.BeginComputePass();
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group);
        pass.DispatchWorkgroups(2);
        pass.End();
        encoder.CopyBufferToBuffer(storage, 0, readback, 0, 32);
        Device.Queue.Submit([encoder.Finish()]);

        Assert.True(readback.Map(GpuBufferUsage.MapModeRead, 0, 32));
        var bytes = readback.ReadMapped(0, 32);
        readback.Unmap();

        var values = Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(bytes, i * 4)).ToArray();
        Assert.Equal([1u, 2, 5, 10, 17, 26, 37, 50], values);
    }

    [Fact]
    public void An_uploaded_texture_is_sampled_by_a_fragment_shader()
    {
        // A 2x1 texture, red then blue, drawn with nearest filtering over a 4x4 target: left half red, right half blue.
        using var source = Device.CreateTexture(new GpuTextureDescriptor(new GpuExtent3D(2, 1), "rgba8unorm",
            GpuTextureUsage.TextureBinding | GpuTextureUsage.CopyDst));
        Device.Queue.WriteTexture(new GpuImageCopyTexture(source), [255, 0, 0, 255, 0, 0, 255, 255], new GpuTextureDataLayout(0, 8, 1),
            new GpuExtent3D(2, 1));
        const string shader = """
            @group(0) @binding(0) var s: sampler;
            @group(0) @binding(1) var t: texture_2d<f32>;
            struct Out { @builtin(position) pos: vec4f, @location(0) uv: vec2f };
            @vertex fn vs(@builtin(vertex_index) i: u32) -> Out {
              var p = array<vec2f, 3>(vec2f(-1.0, -1.0), vec2f(3.0, -1.0), vec2f(-1.0, 3.0));
              var o: Out;
              o.pos = vec4f(p[i], 0.0, 1.0);
              o.uv = vec2f((p[i].x + 1.0) / 2.0, (1.0 - p[i].y) / 2.0);
              return o;
            }
            @fragment fn fs(in: Out) -> @location(0) vec4f { return textureSample(t, s, in.uv); }
            """;
        using var module = Device.CreateShaderModule(shader);
        using var pipeline = Device.CreateRenderPipeline(new GpuRenderPipelineDescriptor(null, new GpuVertexState(module, "vs", []))
        {
            Fragment = new GpuFragmentState(module, "fs", [new GpuColorTargetState("rgba8unorm")]),
        });
        using var sampler = Device.CreateSampler(new GpuSamplerDescriptor());
        using var sourceView = source.CreateView();
        using var layout = pipeline.GetBindGroupLayout(0);
        using var group = Device.CreateBindGroup(layout,
            [new GpuBindGroupEntry(0) { Sampler = sampler }, new GpuBindGroupEntry(1) { TextureView = sourceView }]);
        using var target = RenderTarget(4, 4);
        using var view = target.CreateView();
        using var encoder = Device.CreateCommandEncoder();
        var pass = encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(0, 0, 0, 1), "clear", "store")]));
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group);
        pass.Draw(3);
        pass.End();
        Device.Queue.Submit([encoder.Finish()]);

        var pixels = ReadTexture(target);

        Assert.Equal([255, 0, 0, 255], Pixel(pixels, 4, 0, 2));
        Assert.Equal([0, 0, 255, 255], Pixel(pixels, 4, 3, 2));
    }

    [Fact]
    public void A_validation_error_goes_to_the_error_scope()
    {
        Device.PushErrorScope("validation");
        // A uniform buffer that is also a map-read buffer is invalid.
        using var buffer = Device.CreateBuffer(new GpuBufferDescriptor(16, GpuBufferUsage.MapRead | GpuBufferUsage.Uniform));

        var error = Device.PopErrorScope();

        Assert.NotNull(error);
        Assert.Equal("validation", error.Type);
    }

    [Fact]
    public void The_canvas_context_presents_its_frame_as_bgra()
    {
        using var context = _gpu.CreateCanvasContext(3, 2);
        context.Configure(Device, "rgba8unorm", GpuTextureUsage.RenderAttachment, "opaque");
        using (var view = context.GetCurrentTexture().CreateView())
        using (var encoder = Device.CreateCommandEncoder())
        {
            encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(0, 0, 1, 0.5), "clear", "store")]))
                .End();
            Device.Queue.Submit([encoder.Finish()]);
        }

        var frame = context.Present();

        Assert.NotNull(frame);
        Assert.Equal((3, 2), (frame.Width, frame.Height));
        // Blue in BGRA, alpha forced to opaque.
        Assert.Equal([255, 0, 0, 255], frame.Pixels.Span[..4].ToArray());
        Assert.Null(context.Present());
    }

    [Fact]
    public void Used_up_and_ended_objects_are_refused_and_the_device_keeps_working()
    {
        using var texture = RenderTarget(2, 2);
        using var view = texture.CreateView();
        var encoder = Device.CreateCommandEncoder();
        var pass = encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(0, 0, 1, 1), "clear", "store")]));

        // A second pass, or finish(), while the pass is open; the pass after end(); the encoder after finish(); a command buffer submitted twice.
        Assert.ThrowsAny<InvalidOperationException>(() => encoder.BeginComputePass());
        Assert.ThrowsAny<InvalidOperationException>(() => encoder.Finish());
        pass.End();
        Assert.ThrowsAny<InvalidOperationException>(() => pass.Draw(3));
        Assert.ThrowsAny<InvalidOperationException>(() => pass.End());
        var commands = encoder.Finish();
        Assert.ThrowsAny<InvalidOperationException>(() => encoder.BeginComputePass());
        Assert.ThrowsAny<InvalidOperationException>(() => encoder.Finish());
        Device.Queue.Submit([commands]);
        Assert.ThrowsAny<InvalidOperationException>(() => Device.Queue.Submit([commands]));

        Assert.Equal([0, 0, 255, 255], ReadTexture(texture).AsSpan(0, 4).ToArray());
    }

    [Fact]
    public void A_canvas_texture_held_after_present_is_destroyed_so_using_it_is_a_validation_error()
    {
        using var context = _gpu.CreateCanvasContext(2, 2);
        context.Configure(Device, "bgra8unorm", GpuTextureUsage.RenderAttachment, "opaque");
        var old = context.GetCurrentTexture();
        using (var view = old.CreateView())
        using (var encoder = Device.CreateCommandEncoder())
        {
            encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(view, new GpuColor(1, 0, 0, 1), "clear", "store")])).End();
            Device.Queue.Submit([encoder.Finish()]);
        }

        Assert.NotNull(context.Present());

        Device.PushErrorScope("validation");
        using (var staleView = old.CreateView())
        using (var encoder = Device.CreateCommandEncoder())
        {
            encoder.BeginRenderPass(new GpuRenderPassDescriptor([new GpuRenderPassColorAttachment(staleView, new GpuColor(0, 1, 0, 1), "clear", "store")])).End();
            Device.Queue.Submit([encoder.Finish()]);
        }

        Assert.NotNull(Device.PopErrorScope());
        Assert.NotEqual(context.GetCurrentTexture(), old);
    }

    [Fact]
    public void A_released_device_refuses_calls()
    {
        var device = _adapter.RequestDevice("released");
        device.Dispose();

        Assert.ThrowsAny<InvalidOperationException>(() => device.CreateBuffer(new GpuBufferDescriptor(16, GpuBufferUsage.CopyDst)));
        Assert.ThrowsAny<InvalidOperationException>(() => device.CreateCommandEncoder());
        using var buffer = Device.CreateBuffer(new GpuBufferDescriptor(16, GpuBufferUsage.CopyDst));
        Assert.ThrowsAny<InvalidOperationException>(() => device.Queue.WriteBuffer(buffer, 0, [1, 2, 3, 4]));
    }

    public void Dispose()
    {
        Device.Dispose();
        _adapter.Dispose();
        (_gpu as IDisposable)?.Dispose();
        GC.SuppressFinalize(this);
    }

    private IGpuTexture RenderTarget(uint width, uint height) => Device.CreateTexture(new GpuTextureDescriptor(new GpuExtent3D(width, height),
        "rgba8unorm", GpuTextureUsage.RenderAttachment | GpuTextureUsage.CopySrc | GpuTextureUsage.TextureBinding));

    // The texture's RGBA8 pixels, rows top to bottom, read back through a buffer (rows padded to 256 bytes).
    private byte[] ReadTexture(IGpuTexture texture)
    {
        var width = texture.Size.Width;
        var height = texture.Size.Height;
        const uint row = 256;
        using var buffer = Device.CreateBuffer(new GpuBufferDescriptor(row * height, GpuBufferUsage.MapRead | GpuBufferUsage.CopyDst));
        using var encoder = Device.CreateCommandEncoder();
        encoder.CopyTextureToBuffer(new GpuImageCopyTexture(texture), new GpuImageCopyBuffer(buffer, new GpuTextureDataLayout(0, row, height)),
            new GpuExtent3D(width, height));
        Device.Queue.Submit([encoder.Finish()]);
        Assert.True(buffer.Map(GpuBufferUsage.MapModeRead, 0, buffer.Size));
        var padded = buffer.ReadMapped(0, buffer.Size);
        buffer.Unmap();
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            padded.AsSpan((int)(y * row), (int)width * 4).CopyTo(pixels.AsSpan((int)(y * width * 4)));
        }

        return pixels;
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();
}

/// <summary>The GPU contract on wgpu-native.</summary>
public sealed class WgpuGpuContract : GpuContract
{
    protected override IGpu CreateGpu() => new WgpuGpu();
}

/// <summary>wgpu without an adapter (switched off, as on a machine without a driver): no GPU needed, runs everywhere.</summary>
public sealed class WgpuGpuWithoutAdapterTests
{
    [Fact]
    public void RequestAdapter_returns_null()
    {
        using var gpu = new WgpuGpu(disabled: true);

        Assert.Null(gpu.RequestAdapter(new GpuRequestAdapterOptions()));
        Assert.Equal("bgra8unorm", gpu.PreferredCanvasFormat);
    }
}

/// <summary>
/// The GPU contract through the GPU process's proxies (#1222): the renderer's <see cref="ManagedWebEngine.Ipc.GpuClient"/>
/// over a real connection to the GPU process's server, which runs wgpu-native in this test process.
/// </summary>
public sealed class IpcWgpuGpuContract : GpuContract
{
    protected override IGpu CreateGpu() => new ProxiedGpu(new WgpuGpu(), null);

    [Fact]
    public async Task Ending_the_gpu_process_loses_the_device_and_a_new_connection_works_again()
    {
        using var gpu = new ProxiedGpu(new WgpuGpu(), null);
        using var adapter = gpu.RequestAdapter(new GpuRequestAdapterOptions())!;
        using var device = adapter.RequestDevice("lost");
        var lost = new TaskCompletionSource<(string Reason, string Message)>();
        device.Lost += (reason, message) => lost.TrySetResult((reason, message));

        gpu.EndConnections();

        var (reason, _) = await lost.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("unknown", reason);
        // The lost device's calls are dropped, not thrown; a new adapter connects anew.
        device.Queue.Submit([]);
        Assert.NotNull(gpu.RequestAdapter(new GpuRequestAdapterOptions()));
    }
}

/// <summary>A GPU process's server on a socket of its own and the renderer's client connected to it; disposing ends both.</summary>
internal sealed class ProxiedGpu : IGpu, IWebGlBackend, IDisposable
{
    private readonly IGpu? _gpu;
    private readonly IWebGlBackend? _webGl;
    private readonly string _endpoint;
    private CancellationTokenSource _stop = new();
    private readonly string _directory = Directory.CreateTempSubdirectory("mwe-gpu-").FullName;
    private readonly IDisposable? _backend;
    private Task _serving;

    public ProxiedGpu(IGpu? gpu, IWebGlBackend? webGl)
    {
        _backend = gpu as IDisposable;
        (_gpu, _webGl) = (gpu, webGl);
        _endpoint = ManagedWebEngine.Ipc.IpcTransport.NewEndpoint(_directory, "gpu.sock");
        _serving = Serve();
        Client = new ManagedWebEngine.Ipc.GpuClient(() => ManagedWebEngine.Ipc.IpcTransport.ConnectAsync(_endpoint).GetAwaiter().GetResult(), _directory);
    }

    private Task Serve()
    {
        var listening = new TaskCompletionSource();
        var serving = ManagedWebEngine.Ipc.GpuServer.ServeAsync(_gpu, _webGl, _endpoint, () => listening.TrySetResult(), _stop.Token);
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        return serving;
    }

    public ManagedWebEngine.Ipc.GpuClient Client { get; }

    /// <summary>Breaks the client's connection, as when the GPU process ends; the server serves the next one.</summary>
    public void EndConnections()
    {
        _stop.Cancel();
        _serving.Wait(TimeSpan.FromSeconds(10));
        _stop.Dispose();
        _stop = new CancellationTokenSource();
        _serving = Serve();
    }

    public string PreferredCanvasFormat => Client.PreferredCanvasFormat;

    public IGpuAdapter? RequestAdapter(GpuRequestAdapterOptions options) => Client.RequestAdapter(options);

    public IGpuCanvasContext CreateCanvasContext(int width, int height) => Client.CreateCanvasContext(width, height);

    public IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes) => Client.CreateContext(width, height, attributes);

    public void Dispose()
    {
        Client.Dispose();
        _stop.Cancel();
        _serving.Wait(TimeSpan.FromSeconds(10));
        _backend?.Dispose();
        _stop.Dispose();
        Directory.Delete(_directory, recursive: true);
    }
}
