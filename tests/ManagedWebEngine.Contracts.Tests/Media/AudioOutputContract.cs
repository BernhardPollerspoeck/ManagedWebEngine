using ManagedWebEngine.Media;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The contract of an audio output (#1509): a write never blocks and takes only what fits, the clock (played frames) never
/// goes back and never runs ahead of the written frames, the latency stays within reason, and Stop closes the output, which
/// opens again with its clock at 0. Every audio output (the test sink, the media process's proxy, GStreamer) derives a class.
/// </summary>
public abstract class AudioOutputContract
{
    protected const int Rate = 48_000;
    protected const int Channels = 2;
    protected static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    protected abstract IAudioOutput CreateOutput();

    /// <summary>How many frames the clock may stay behind the written frames once the device has played what it got.</summary>
    protected virtual long ClockLag => 0;

    [Fact]
    public void Clock_runs_monotonically_up_to_the_written_frames()
    {
        using var output = CreateOutput();
        output.Open(new AudioOutputFormat(Rate, Channels));
        Assert.Equal(AudioOutputState.Playing, output.State);

        // Half a second of a sine tone, written as the output takes it; then the clock runs on to it.
        const long total = Rate / 2;
        var block = new float[128 * Channels];
        var (written, lastPlayed) = (0L, 0L);
        var deadline = DateTime.UtcNow + Generous;
        while (written < total || output.PlayedFrames < total - ClockLag)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Stuck at {written} written, {output.PlayedFrames} played.");
            if (written < total)
            {
                for (var i = 0; i < block.Length; i += Channels)
                {
                    block[i] = block[i + 1] = Sine(written + i / Channels);
                }

                var took = output.Write(block);
                Assert.InRange(took, 0, 128);
                written += took;
            }

            var played = output.PlayedFrames;
            Assert.InRange(played, lastPlayed, written);
            Assert.InRange(output.Latency, 0, 5);
            lastPlayed = played;
            Thread.Yield();
        }

        Assert.Equal(AudioOutputState.Playing, output.State);
    }

    [Fact]
    public void Stop_closes_the_output_and_it_opens_again_with_its_clock_at_zero()
    {
        using var output = CreateOutput();
        output.Open(new AudioOutputFormat(Rate, Channels));
        Assert.True(output.Write(new float[128 * Channels]) > 0);

        output.Stop();

        Assert.Equal(AudioOutputState.Closed, output.State);
        Assert.Equal(0, output.Write(new float[128 * Channels]));
        Assert.Equal(0, output.WritableFrames);

        output.Open(new AudioOutputFormat(Rate / 2, 1));
        Assert.Equal(AudioOutputState.Playing, output.State);
        Assert.Equal(0, output.PlayedFrames);
        Assert.True(output.WritableFrames > 0);
    }

    protected static float Sine(long frame) => (float)Math.Sin(2 * Math.PI * 440 * frame / Rate);
}

/// <summary>The contract against the test sink of <see cref="TestMediaBackend"/>, which plays what it takes at once.</summary>
public sealed class TestAudioOutputContractTests : AudioOutputContract
{
    protected override IAudioOutput CreateOutput() => new TestAudioOutput { PlaysAtOnce = true };
}
