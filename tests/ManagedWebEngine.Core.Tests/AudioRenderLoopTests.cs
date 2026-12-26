using ManagedWebEngine.Media;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The engine's own sound (#1509) through Core's internal render loop: a sine tone to the test media backend's audio output,
/// whose sink keeps every sample. The device plays in steps the test sets, so the run is the same every time.
/// </summary>
public sealed class AudioRenderLoopTests
{
    private const int Rate = 48_000;
    private const int Channels = 2;
    private const double Frequency = 440;

    [Fact]
    public void Sine_tone_arrives_whole_and_in_order_with_a_steady_clock_over_sixty_seconds()
    {
        var backend = new TestMediaBackend { AudioOutputCapacity = 2048 };
        long frame = 0;
        using var loop = AudioRenderLoop.Open(backend, new AudioOutputFormat(Rate, Channels), samples =>
        {
            for (var i = 0; i < samples.Length; i += Channels, frame++)
            {
                samples[i] = samples[i + 1] = Sine(frame);
            }
        })!;
        var output = backend.AudioOutputs.Single();

        // The device plays 480 frames (10 ms) per step, 6000 steps: 60 s of sound. Clock and latency after every step.
        var (lastTime, minLatency, maxLatency) = (0.0, double.MaxValue, 0.0);
        for (var step = 0; step < 6000; step++)
        {
            loop.Pump();
            output.Play(480);
            Assert.True(loop.CurrentTime >= lastTime, $"The clock went back at step {step}.");
            lastTime = loop.CurrentTime;
            (minLatency, maxLatency) = (Math.Min(minLatency, loop.OutputLatency), Math.Max(maxLatency, loop.OutputLatency));
        }

        Assert.Equal(60.0, loop.CurrentTime, 9);
        Assert.InRange(minLatency, TestAudioOutput.DeviceLatency, 2048.0 / Rate + TestAudioOutput.DeviceLatency);
        Assert.InRange(maxLatency - minLatency, 0, 2048.0 / Rate);

        // Every sample the loop rendered reached the sink, in order and without a gap.
        var received = output.Received;
        Assert.InRange(loop.RenderedFrames - output.ReceivedFrames, 0, AudioRenderLoop.Quantum - 1);
        Assert.True(output.ReceivedFrames >= 60 * Rate, $"Only {output.ReceivedFrames} frames arrived.");
        for (var i = 0; i < received.Length; i++)
        {
            if (received[i] != Sine(i / Channels))
            {
                Assert.Fail($"Sample {i} is {received[i]}, not {Sine(i / Channels)}.");
            }
        }
    }

    [Fact]
    public void A_failed_output_ends_the_loop()
    {
        var backend = new TestMediaBackend();
        using var loop = AudioRenderLoop.Open(backend, new AudioOutputFormat(Rate, 1), samples => samples.Fill(0.5f))!;
        backend.AudioOutputs.Single().Fail("The device is gone.");

        Assert.Equal(AudioOutputState.Failed, loop.State);
        Assert.Equal(0, loop.Pump());
    }

    private static float Sine(long frame) => (float)Math.Sin(2 * Math.PI * Frequency * frame / Rate);
}
