using System.Buffers.Binary;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Contracts.Tests.WebAudio;

/// <summary>
/// The Web Audio contract (#1510) every renderer must keep: a graph renders whole quanta from a source's start frame, the
/// AudioParam timeline (also a value curve cut by cancelAndHoldAtTime), a source's end as one Ended event, the errors the page
/// sees by name, and the limits that keep a page from making the engine allocate without bound.
/// </summary>
public abstract class WebAudioEngineContract
{
    protected const float Rate = 48000;

    protected abstract IWebAudioEngine CreateEngine();

    private static IAudioNode Node(IAudioGraph graph, AudioNodeKind kind) => graph.CreateNode(kind, new AudioNodeOptions());

    [Fact]
    public void A_constant_source_renders_from_its_start_frame_and_ends_once()
    {
        using var graph = CreateEngine().CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        source.Param("offset")!.Value = 0.25f;
        source.Connect(graph.Destination, 0, 0);
        var ended = new List<int>();
        graph.Ended += node => ended.Add(node.Id);
        source.Start(100 / (double)Rate, 0, double.PositiveInfinity);
        source.Stop(300 / (double)Rate);

        var output = graph.RenderOffline(512, TestContext.Current.CancellationToken)[0];

        Assert.Equal(512, output.Length);
        Assert.All(output[..100], v => Assert.Equal(0, v));
        Assert.All(output[100..300], v => Assert.Equal(0.25f, v));
        Assert.All(output[300..], v => Assert.Equal(0, v));
        Assert.Equal([source.Id], ended);
        Assert.Equal(512, graph.RenderedFrames);
    }

    [Fact]
    public void Cancel_and_hold_in_a_value_curve_keeps_its_pace_and_holds_the_value_reached()
    {
        using var graph = CreateEngine().CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueCurveAtTime([0, 1], 0, 1024 / (double)Rate);
        offset.CancelAndHoldAtTime(512 / (double)Rate);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(1024, TestContext.Current.CancellationToken)[0];

        Assert.Equal(0.25f, output[256], 3);
        Assert.All(output[600..], v => Assert.Equal(0.5f, v, 3));
    }

    [Fact]
    public void Errors_carry_the_names_the_page_sees()
    {
        var engine = CreateEngine();
        using var graph = engine.CreateGraph(Rate, 1);
        using var other = engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.Oscillator);

        Assert.Equal("InvalidStateError", Assert.Throws<WebAudioException>(() => source.Stop(0)).Name);
        Assert.Throws<WebAudioException>(() => source.Connect(other.Destination, 0, 0));
        Assert.Equal("NotSupportedError", Assert.Throws<WebAudioException>(() => engine.CreateGraph(1000, 1)).Name);
    }

    [Fact]
    public void Too_large_renderings_and_decodings_are_refused_instead_of_allocated()
    {
        var engine = CreateEngine();
        using var graph = engine.CreateGraph(Rate, 32);

        Assert.Equal("NotSupportedError", Assert.Throws<WebAudioException>(() => graph.RenderOffline(int.MaxValue, TestContext.Current.CancellationToken)).Name);

        // A WAV header of 3 kHz below the AudioBuffer's minimum rate, and one whose resampling would pass the sample limit.
        Assert.Null(engine.Decode(Wav(channels: 1, rate: 2999, frames: 16), Rate));
        Assert.Null(engine.Decode(Wav(channels: 32, rate: 3000, frames: 100_000), 768000));
        Assert.Equal(16, engine.Decode(Wav(channels: 1, rate: 48000, frames: 16), Rate)?.Length);
    }

    // A RIFF WAVE header of 16-bit PCM with silent frames.
    private static byte[] Wav(int channels, int rate, int frames)
    {
        var data = frames * channels * 2;
        var file = new byte[44 + data];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), rate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), data);
        return file;
    }
}

/// <summary>The managed renderer on the Web Audio contract.</summary>
public sealed class ManagedWebAudioEngineContractTests : WebAudioEngineContract
{
    protected override IWebAudioEngine CreateEngine() => new ManagedWebAudioEngine();
}
