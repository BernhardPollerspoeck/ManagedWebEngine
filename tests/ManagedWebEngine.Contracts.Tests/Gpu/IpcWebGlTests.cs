using ManagedWebEngine.Gpu;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGl.Tests;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Contracts.Tests.Gpu;

/// <summary>
/// WebGL through the GPU process's proxies (#1222): the renderer's <see cref="GpuClient"/> over a real connection to the GPU
/// process's server, which runs WebGL's validation layer over the fake GL of its own tests (no driver needed).
/// </summary>
public sealed class IpcWebGlTests : IDisposable
{
    private const int ArrayBuffer = 0x8892, StaticDraw = 0x88E4, ColorBufferBit = 0x4000, Rgba = 0x1908, UnsignedByte = 0x1401;
    private const int NoError = 0, InvalidEnum = 0x0500, InvalidOperation = 0x0502, ContextLostWebGl = 0x9242;

    private readonly FakeGles _gl = new();
    private readonly ProxiedGpu _gpu;

    public IpcWebGlTests() => _gpu = new ProxiedGpu(null, new FakeWebGlBackend(_gl));

    public void Dispose() => _gpu.Dispose();

    private IWebGlContext NewContext(int width = 16, int height = 16) =>
        _gpu.CreateContext(width, height, new WebGlContextAttributes()) ?? throw new InvalidOperationException("No WebGL context.");

    [Fact]
    public void Calls_reach_the_driver_and_errors_come_back()
    {
        var context = NewContext();
        Assert.Equal((16, 16), (context.Width, context.Height));
        var buffer = context.CreateBuffer();
        context.BindBuffer(ArrayBuffer, buffer);
        context.BufferData(ArrayBuffer, 16, StaticDraw);
        Assert.Equal(NoError, context.GetError());
        Assert.Contains(16L, _gl.BufferDataSizes);

        context.BindBuffer(0x1234, buffer);
        Assert.Equal(InvalidEnum, context.GetError());
        Assert.Equal(NoError, context.GetError());

        Assert.True(context.IsObject(buffer));
        context.Delete(buffer);
        Assert.False(context.IsObject(buffer));
        // Deleting it again is a no-op, and using it is refused, as in the GPU's own process.
        context.Delete(buffer);
        Assert.Equal(NoError, context.GetError());
        context.BindBuffer(ArrayBuffer, buffer);
        Assert.Equal(InvalidOperation, context.GetError());
    }

    [Fact]
    public void Read_pixels_and_the_frame_come_back_through_shared_memory()
    {
        _gl.PixelValue = 200;
        var context = NewContext(64, 64);
        context.Clear(ColorBufferBit);

        // 64×64 RGBA is 16 KiB: above the inline limit, so both travel through the connection's shared memory.
        var pixels = new byte[64 * 64 * 4];
        context.ReadPixels(0, 0, 64, 64, Rgba, UnsignedByte, pixels, WebGlArrayType.Uint8);
        Assert.Equal(NoError, context.GetError());
        Assert.All(pixels, b => Assert.Equal(200, b));

        var frame = context.Snapshot();
        Assert.NotNull(frame);
        Assert.Equal((64, 64), (frame.Width, frame.Height));
        Assert.All(frame.Pixels.ToArray(), b => Assert.Equal(200, b));
    }

    [Fact]
    public async Task Ending_the_gpu_process_loses_the_context_and_restoring_makes_a_new_one_that_refuses_the_old_objects()
    {
        var context = NewContext();
        var old = context.CreateBuffer();
        context.BindBuffer(ArrayBuffer, old);
        Assert.Equal(NoError, context.GetError());
        var lost = new TaskCompletionSource();
        context.Lost += () => lost.TrySetResult();

        _gpu.EndConnections();

        await lost.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(context.IsContextLost);
        // WebGL 1.0: the first getError after the loss is CONTEXT_LOST_WEBGL; the lost context's calls are no-ops.
        Assert.Equal(ContextLostWebGl, context.GetError());
        Assert.Equal(NoError, context.GetError());
        context.BindBuffer(ArrayBuffer, old);
        Assert.Null(context.Snapshot());

        context.RestoreContext();

        Assert.False(context.IsContextLost);
        context.BindBuffer(ArrayBuffer, old);
        Assert.Equal(InvalidOperation, context.GetError());
        var fresh = context.CreateBuffer();
        context.BindBuffer(ArrayBuffer, fresh);
        context.BufferData(ArrayBuffer, 8, StaticDraw);
        Assert.Equal(NoError, context.GetError());
        Assert.Contains(8L, _gl.BufferDataSizes);
    }

    [Fact]
    public void A_command_that_fails_before_it_read_its_arguments_is_skipped_whole_and_the_batch_goes_on()
    {
        var context = NewContext();
        var buffer = context.CreateBuffer();

        // A command for a context the GPU process does not know fails on its first argument; the rest of its arguments
        // must not be read as the next commands.
        var channel = _gpu.Client.Channel()!;
        var w = channel.Command(GpuOp.WebGlBindBuffer);
        w.Write(4242);
        w.Write(ArrayBuffer);
        w.Write(0);
        w.Write((byte)0);
        context.BindBuffer(ArrayBuffer, buffer);
        context.BufferData(ArrayBuffer, 24, StaticDraw);

        Assert.Equal(NoError, context.GetError());
        Assert.False(channel.IsBroken);
        Assert.False(context.IsContextLost);
        Assert.Contains(24L, _gl.BufferDataSizes);
    }

    /// <summary>The GPU process's WebGL backend in this test: validation layer contexts over one fake GL.</summary>
    private sealed class FakeWebGlBackend(FakeGles gl) : IWebGlBackend
    {
        public IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes) =>
            new WebGlContext(gl, width, height, attributes, () => { }, () => { });
    }
}
