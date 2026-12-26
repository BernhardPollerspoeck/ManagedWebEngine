using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The audio output (#1509) through the media process's wire: the media server runs in this test process with the test
/// backend, whose sink keeps every sample and plays what it takes at once; the renderer's proxy (MediaClient) writes into the
/// ring in shared memory as a renderer does. 60 s of a sine tone must arrive whole and in order, with a clock that never goes
/// back and a latency that stays within the ring; an ended media process fails the output without blocking a write.
/// </summary>
public sealed class AudioOutputThroughProcessContractTests : AudioOutputContract, IDisposable
{
    private readonly string _folder = IpcEngineConnection.CreateSessionDirectory();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(MediaClient Client, Task Serving)> _served = [];

    public void Dispose()
    {
        foreach (var (client, _) in _served)
        {
            client.Dispose();
        }

        _stop.Cancel();
        foreach (var (_, serving) in _served)
        {
            serving.Wait(TimeSpan.FromSeconds(10));
        }

        _stop.Dispose();
        IpcEngineConnection.TryDelete(_folder);
    }

    protected override IAudioOutput CreateOutput() =>
        Serve(new TestMediaBackend { AudioOutputPlaysAtOnce = true }).CreateAudioOutput()!;

    [Fact]
    public void Sine_tone_arrives_whole_and_in_order_with_a_steady_clock_over_sixty_seconds()
    {
        var backend = new TestMediaBackend { AudioOutputPlaysAtOnce = true, AudioOutputCapacity = 1024 };
        using var output = Serve(backend).CreateAudioOutput()!;
        output.Open(new AudioOutputFormat(Rate, Channels));
        Assert.Equal(AudioOutputState.Playing, output.State);

        // 60 s of sound in blocks of 128 frames; a block the ring takes only in part is written on from where it stopped.
        const long total = 60L * Rate;
        var block = new float[128 * Channels];
        var (written, lastPlayed, maxLatency) = (0L, 0L, 0.0);
        var deadline = DateTime.UtcNow + Generous;
        while (written < total)
        {
            var start = written - written % 128;
            for (var i = 0; i < block.Length; i += Channels)
            {
                block[i] = block[i + 1] = Sine(start + i / Channels);
            }

            var offset = (int)(written - start);
            written += output.Write(block.AsSpan(offset * Channels));
            var played = output.PlayedFrames;
            Assert.True(played >= lastPlayed, $"The clock went back from {lastPlayed} to {played}.");
            Assert.True(played <= written, $"The clock ({played}) is ahead of the written frames ({written}).");
            lastPlayed = played;
            maxLatency = Math.Max(maxLatency, output.Latency);
            if (output.WritableFrames == 0)
            {
                // The ring is full: the media process empties it every few milliseconds.
                Assert.True(DateTime.UtcNow < deadline, $"The ring stays full after {written} frames.");
                Thread.Yield();
            }
        }

        var sink = backend.AudioOutputs.Single();
        var waited = SpinWait.SpinUntil(() => output.PlayedFrames == total, Generous);
        Assert.True(waited, $"The clock stopped at {output.PlayedFrames} of {total} frames.");
        Assert.Equal(total, sink.ReceivedFrames);
        Assert.InRange(maxLatency, 0, MediaClient.RemoteAudioOutput.RingSeconds + TestAudioOutput.DeviceLatency + 1e-9);
        var received = sink.Received;
        for (var i = 0; i < received.Length; i++)
        {
            if (received[i] != Sine(i / Channels))
            {
                Assert.Fail($"Sample {i} is {received[i]}, not {Sine(i / Channels)}.");
            }
        }
    }

    [Fact]
    public async Task Media_process_end_fails_the_output_without_blocking()
    {
        var backend = new TestMediaBackend();
        var client = Serve(backend);
        using var output = client.CreateAudioOutput()!;
        var error = new TaskCompletionSource<AudioOutputEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.EventRaised += (_, e) =>
        {
            if (e.Kind == AudioOutputEventKind.Error)
            {
                error.TrySetResult(e);
            }
        };
        output.Open(new AudioOutputFormat(Rate, 1));
        Assert.Equal(AudioOutputState.Playing, output.State);

        // The media server stops: its connection ends, as when the media process is killed.
        await _stop.CancelAsync();

        var failed = await error.Task.WaitAsync(Generous, TestContext.Current.CancellationToken);
        Assert.Equal("The media process ended.", failed.Message);
        Assert.Equal(AudioOutputState.Failed, output.State);
        Assert.Equal(0, output.Write(new float[1024]));
        Assert.Equal(0, output.WritableFrames);
    }

    [Fact]
    public void Device_events_reach_the_renderer()
    {
        var backend = new TestMediaBackend();
        using var output = Serve(backend).CreateAudioOutput()!;
        var events = new List<AudioOutputEvent>();
        var failed = new ManualResetEventSlim();
        output.EventRaised += (_, e) =>
        {
            lock (events)
            {
                events.Add(e);
            }

            if (e.Kind == AudioOutputEventKind.Error)
            {
                failed.Set();
            }
        };
        output.Open(new AudioOutputFormat(Rate, Channels));
        var sink = backend.AudioOutputs.Single();

        sink.ChangeDevice();
        sink.Fail("The device is gone.");

        Assert.True(failed.Wait(Generous, TestContext.Current.CancellationToken));
        lock (events)
        {
            Assert.Equal([AudioOutputEventKind.DeviceChanged, AudioOutputEventKind.Error], events.Select(e => e.Kind));
            Assert.Equal("The device is gone.", events[1].Message);
        }

        Assert.Equal(AudioOutputState.Failed, output.State);
        Assert.Equal(0, output.Write(new float[256]));
        Assert.Equal(0, output.WritableFrames);

        // The failed output still frees its device in the media process, and opens again on a new one.
        output.Stop();
        Assert.True(SpinWait.SpinUntil(() => sink.IsDisposed, Generous), "The media process kept the failed device.");
        output.Open(new AudioOutputFormat(Rate, Channels));
        Assert.Equal(AudioOutputState.Playing, output.State);
        Assert.Equal(2, backend.AudioOutputs.Count);
    }

    [Fact]
    public void Without_an_output_in_the_media_process_open_fails_with_its_reason()
    {
        using var output = Serve(null).CreateAudioOutput()!;
        AudioOutputEvent? error = null;
        output.EventRaised += (_, e) => error = e;

        output.Open(new AudioOutputFormat(Rate, Channels));

        Assert.Equal(AudioOutputState.Failed, output.State);
        Assert.Equal("The media process has no audio output on this system.", error?.Message);
    }

    private MediaClient Serve(IMediaBackend? backend)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, $"audio-{_served.Count}.sock");
        var listening = new TaskCompletionSource();
        var serving = MediaServer.ServeAsync(backend, endpoint, () => listening.TrySetResult(), _stop.Token);
        Assert.True(listening.Task.Wait(Generous));
        var client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult(), _folder);
        _served.Add((client, serving));
        return client;
    }
}

/// <summary>
/// The audio output contract (#1509) on the system's GStreamer: <c>appsrc ! audioconvert ! audioresample</c> into a fakesink
/// that plays in real time (no audio device in the containers). Skipped where GStreamer or one of these elements is missing.
/// </summary>
public sealed class GStreamerAudioOutputContractTests : AudioOutputContract
{
    // The sink may hold back its last buffers, up to the pipeline's queue.
    protected override long ClockLag => (long)(Rate * GStreamerAudioOutput.BufferSeconds);

    protected override IAudioOutput CreateOutput()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || GStreamerMediaBackend.TryCreate() is null, "GStreamer is not installed.");
        foreach (var element in new[] { "appsrc", "audioconvert", "audioresample", "fakesink" })
        {
            var factory = Native.gst_element_factory_find(element);
            Assert.SkipWhen(factory == 0, $"The GStreamer element {element} is missing.");
            Native.gst_object_unref(factory);
        }

        return GStreamerMediaBackend.TryCreate("fakesink sync=true")!.CreateAudioOutput()!;
    }
}
