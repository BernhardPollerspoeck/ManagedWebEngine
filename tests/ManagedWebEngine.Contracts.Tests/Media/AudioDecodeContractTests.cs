using System.Buffers.Binary;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// decodeAudioData's decoding in the media backend (#1510) through the media process's wire: the media server runs in this
/// test process with the test backend, the renderer's proxy (MediaClient) asks it as a renderer does. The file and the wanted
/// rate arrive unchanged, the samples come back whole, and a file the backend cannot decode is null, also without a backend.
/// </summary>
public sealed class AudioDecodeThroughProcessContractTests : IDisposable
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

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
            serving.Wait(Generous);
        }

        _stop.Dispose();
        IpcEngineConnection.TryDelete(_folder);
    }

    [Fact]
    public void Decoded_samples_come_back_whole_and_an_undecodable_file_is_null()
    {
        (byte[] File, int Rate)? asked = null;
        var samples = Enumerable.Range(0, 3 * 44_100).Select(i => MathF.Sin(i * 0.01f)).ToArray();
        var backend = new TestMediaBackend
        {
            Decoder = (file, rate) =>
            {
                asked = (file, rate);
                return file[0] == 0x4F ? new DecodedAudio(rate, 3, samples) : null;
            },
        };
        var client = Serve(backend);
        var file = new byte[] { 0x4F, 0x67, 0x67, 0x53, 1, 2, 3 };

        var decoded = client.DecodeAudio(file, 44_100);

        Assert.NotNull(decoded);
        Assert.Equal(file, asked?.File);
        Assert.Equal(44_100, asked?.Rate);
        Assert.Equal((44_100, 3, 44_100), (decoded.SampleRate, decoded.Channels, decoded.Frames));
        Assert.Equal(samples, decoded.Samples);
        Assert.Null(client.DecodeAudio([1, 2, 3], 48_000));
        Assert.Null(Serve(null).DecodeAudio(file, 48_000));
    }

    private MediaClient Serve(IMediaBackend? backend)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, $"decode-{_served.Count}.sock");
        var listening = new TaskCompletionSource();
        var serving = MediaServer.ServeAsync(backend, endpoint, () => listening.TrySetResult(), _stop.Token);
        Assert.True(listening.Task.Wait(Generous));
        var client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult(), _folder);
        _served.Add((client, serving));
        return client;
    }
}

/// <summary>
/// The GStreamer backend's decoding (#1510): a WAV file of a 441 Hz sine at 44.1 kHz through decodebin, resampled to the
/// wanted 48 kHz, comes back with its two channels, its length at the new rate and its level; bytes of no format are null.
/// Skipped without GStreamer or its elements.
/// </summary>
public sealed class GStreamerAudioDecodeContractTests
{
    [Fact]
    public void Wav_file_is_decoded_and_resampled_and_garbage_is_null()
    {
        var backend = OperatingSystem.IsWindows() ? null : GStreamerMediaBackend.TryCreate();
        Assert.SkipWhen(backend is null, "GStreamer is not installed.");
        foreach (var element in new[] { "appsrc", "decodebin", "wavparse", "audioconvert", "audioresample", "appsink" })
        {
            var factory = Native.gst_element_factory_find(element);
            Assert.SkipWhen(factory == 0, $"The GStreamer element {element} is missing.");
            Native.gst_object_unref(factory);
        }

        const int frames = 44_100;
        var wav = Wav(frames, 44_100, i => (short)(16_000 * Math.Sin(2 * Math.PI * 441 * i / 44_100.0)));

        var decoded = backend.DecodeAudio(wav, 48_000);

        Assert.NotNull(decoded);
        Assert.Equal((48_000, 2), (decoded.SampleRate, decoded.Channels));
        Assert.InRange(decoded.Frames, 48_000 - 64, 48_000 + 64);
        var peak = decoded.Samples.Max(MathF.Abs);
        Assert.InRange(peak, 16_000 / 32768f * 0.95f, 16_000 / 32768f * 1.05f);
        Assert.Null(backend.DecodeAudio(Enumerable.Repeat((byte)0x5A, 4096).ToArray(), 48_000));
    }

    // A RIFF WAVE file of 16-bit stereo PCM, the same sample on both channels.
    private static byte[] Wav(int frames, int rate, Func<int, short> sample)
    {
        var data = frames * 4;
        var file = new byte[44 + data];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), data);
        for (var i = 0; i < frames; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + i * 4), sample(i));
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(46 + i * 4), sample(i));
        }

        return file;
    }
}
