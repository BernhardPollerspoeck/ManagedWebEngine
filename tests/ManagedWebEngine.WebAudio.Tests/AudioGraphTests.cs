namespace ManagedWebEngine.WebAudio.Tests;

/// <summary>The managed renderer (#1510): offline rendering of small graphs against the values the specification gives.</summary>
public sealed class AudioGraphTests
{
    private const float Rate = 48000;
    private static readonly ManagedWebAudioEngine Engine = new();

    private static IAudioNode Node(IAudioGraph graph, AudioNodeKind kind, AudioNodeOptions? options = null) =>
        graph.CreateNode(kind, options ?? new AudioNodeOptions());

    [Fact]
    public void A_ramp_after_a_running_set_target_starts_from_its_value_when_scheduled()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueAtTime(0, 0);
        offset.SetTargetAtTime(1, 0, 256 / (double)Rate);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);
        var first = graph.RenderOffline(256, TestContext.Current.CancellationToken)[0];

        // Scheduled at frame 256, where the SetTarget is at 1 - 1/e: the ramp goes on from there, without a jump.
        offset.LinearRampToValueAtTime(0, 512 / (double)Rate);
        var second = graph.RenderOffline(256, TestContext.Current.CancellationToken)[0];

        var reached = 1 - Math.Exp(-1);
        Assert.Equal(reached, first[255], 2);
        Assert.Equal(reached, second[0], 2);
        Assert.Equal(reached / 2, second[128], 2);
    }

    [Fact]
    public void Released_nodes_leave_the_rendering_once_nothing_plays_into_them()
    {
        using var graph = new AudioGraph(Rate, 1);
        var idle = Node(graph, AudioNodeKind.Gain);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var envelope = Node(graph, AudioNodeKind.Gain);
        source.Connect(envelope, 0, 0);
        envelope.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);
        source.Stop(256 / (double)Rate);
        Assert.Equal(3, graph.NodeCount);

        // The page dropped all three: the idle gain goes at once, the playing source and its envelope stay while it plays.
        idle.Release();
        source.Release();
        envelope.Release();
        Assert.Equal(1f, graph.RenderOffline(128, TestContext.Current.CancellationToken)[0][127]);
        Assert.Equal(2, graph.NodeCount);

        // Once the source ended it goes, and then its envelope, which nothing plays into any more.
        graph.RenderOffline(512, TestContext.Current.CancellationToken);
        Assert.Equal(0, graph.NodeCount);
        Assert.Equal(0, graph.RenderOffline(128, TestContext.Current.CancellationToken)[0].Max());
    }

    [Fact]
    public void A_constant_source_through_a_gain_renders_the_product_from_its_start_frame()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var gain = Node(graph, AudioNodeKind.Gain);
        gain.Param("gain")!.Value = 0.5f;
        source.Param("offset")!.Value = 0.8f;
        source.Connect(gain, 0, 0);
        gain.Connect(graph.Destination, 0, 0);
        source.Start(200 / (double)Rate, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(512, TestContext.Current.CancellationToken)[0];

        Assert.All(output[..200], v => Assert.Equal(0, v));
        Assert.All(output[200..], v => Assert.Equal(0.4f, v, 6));
    }

    [Fact]
    public void Automation_follows_set_value_linear_and_exponential_ramps_and_set_target()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueAtTime(1, 0);
        offset.LinearRampToValueAtTime(2, 1000 / (double)Rate);
        offset.ExponentialRampToValueAtTime(8, 2000 / (double)Rate);
        offset.SetTargetAtTime(0, 3000 / (double)Rate, 0.01);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(4096, TestContext.Current.CancellationToken)[0];

        Assert.Equal(1.5f, output[500], 5);
        Assert.Equal(2 * MathF.Pow(4, 0.5f), output[1500], 4);
        Assert.Equal(8f, output[2500], 4);
        Assert.Equal(8 * Math.Exp(-(1000 / (double)Rate) / 0.01), output[4000], 3);
    }

    [Fact]
    public void A_value_curve_interpolates_and_an_overlapping_event_is_not_supported()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueCurveAtTime([0, 1, 0], 0, 1024 / (double)Rate);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var error = Assert.Throws<WebAudioException>(() => offset.SetValueAtTime(3, 100 / (double)Rate));
        var output = graph.RenderOffline(1280, TestContext.Current.CancellationToken)[0];

        Assert.Equal("NotSupportedError", error.Name);
        Assert.Equal(0.5f, output[256], 4);
        Assert.Equal(1f, output[512], 4);
        Assert.Equal(0f, output[1200], 4);
    }

    [Fact]
    public void An_oscillator_at_or_above_Nyquist_is_silent()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var oscillator = Node(graph, AudioNodeKind.Oscillator);
        oscillator.Param("frequency")!.Value = 1;
        oscillator.Param("detune")!.Value = (float)(1200 * Math.Log2(Rate / 2));
        oscillator.Connect(graph.Destination, 0, 0);
        oscillator.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(512, TestContext.Current.CancellationToken)[0];

        Assert.All(output, v => Assert.Equal(0, v));
    }

    [Fact]
    public void A_buffer_source_started_without_a_buffer_ends_at_once_and_ignores_a_later_buffer()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.AudioBufferSource);
        source.Connect(graph.Destination, 0, 0);
        var ended = 0;
        graph.Ended += node => ended += node == source ? 1 : 0;
        source.Start(1024 / (double)Rate, 0, double.PositiveInfinity);

        graph.RenderOffline(128, TestContext.Current.CancellationToken);
        Assert.Equal(1, ended);

        source.SetBuffer(new AudioBufferData(Rate, [Enumerable.Repeat(1f, 4096).ToArray()]));
        var output = graph.RenderOffline(2048, TestContext.Current.CancellationToken)[0];
        Assert.All(output, v => Assert.Equal(0, v));
        Assert.Equal(1, ended);
    }

    [Fact]
    public void A_destination_with_fewer_channels_than_the_device_is_mixed_up_to_them()
    {
        using var graph = Engine.CreateGraph(Rate, 2);
        Assert.Throws<WebAudioException>(() => graph.Destination.ChannelCount = 3);
        graph.Destination.ChannelCount = 1;
        var source = Node(graph, AudioNodeKind.ConstantSource);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(128, TestContext.Current.CancellationToken);

        Assert.All(output[0], v => Assert.Equal(1, v));
        Assert.All(output[1], v => Assert.Equal(1, v));
    }

    [Fact]
    public void A_sine_oscillator_matches_the_sine_and_stops_with_an_ended_event()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var oscillator = Node(graph, AudioNodeKind.Oscillator);
        oscillator.Param("frequency")!.Value = 1000;
        oscillator.Connect(graph.Destination, 0, 0);
        oscillator.Start(0, 0, double.PositiveInfinity);
        oscillator.Stop(1024 / (double)Rate);
        var ended = 0;
        graph.Ended += node => ended += node == oscillator ? 1 : 0;

        var output = graph.RenderOffline(2048, TestContext.Current.CancellationToken)[0];

        for (var i = 0; i < 1024; i++)
        {
            Assert.Equal(Math.Sin(2 * Math.PI * 1000 * i / Rate), output[i], 4);
        }

        Assert.All(output[1024..], v => Assert.Equal(0, v));
        Assert.Equal(1, ended);
    }

    [Fact]
    public void A_mono_source_is_up_mixed_to_both_stereo_channels_and_the_stereo_panner_pans_it_by_equal_power()
    {
        using var graph = Engine.CreateGraph(Rate, 2);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var panner = Node(graph, AudioNodeKind.StereoPanner);
        panner.Param("pan")!.Value = 0.5f;
        source.Connect(panner, 0, 0);
        panner.Connect(graph.Destination, 0, 0);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(128, TestContext.Current.CancellationToken);

        var x = (0.5 + 1) / 2;
        Assert.Equal(1 + Math.Cos(x * Math.PI / 2), output[0][10], 5);
        Assert.Equal(1 + Math.Sin(x * Math.PI / 2), output[1][10], 5);
    }

    [Fact]
    public void A_buffer_source_plays_its_buffer_and_loops_it()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.AudioBufferSource);
        source.SetBuffer(new AudioBufferData(Rate, [[1, 2, 3, 4]]));
        source.SetNumber("loop", 1);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(128, TestContext.Current.CancellationToken)[0];

        Assert.Equal([1f, 2, 3, 4, 1, 2, 3, 4], output[..8]);
    }

    [Fact]
    public void A_negative_playback_rate_plays_backwards_into_its_loop_and_from_the_end_of_the_buffer()
    {
        float[] ramp = [1, 2, 3, 4, 5, 6, 7, 8];
        using var looped = Engine.CreateGraph(Rate, 1);
        var source = Node(looped, AudioNodeKind.AudioBufferSource);
        source.SetBuffer(new AudioBufferData(Rate, [ramp]));
        source.SetNumber("loop", 1);
        source.SetNumber("loopStart", 2 / (double)Rate);
        source.SetNumber("loopEnd", 4 / (double)Rate);
        source.Param("playbackRate")!.Value = -1;
        source.Connect(looped.Destination, 0, 0);
        source.Start(0, 6 / (double)Rate, double.PositiveInfinity);

        // From an offset after loopEnd it plays down into the loop [2, 4) and loops there backwards.
        Assert.Equal([7f, 6, 5, 4, 3, 4, 3], looped.RenderOffline(128, TestContext.Current.CancellationToken)[0][..7]);

        using var plain = Engine.CreateGraph(Rate, 1);
        var fromEnd = Node(plain, AudioNodeKind.AudioBufferSource);
        fromEnd.SetBuffer(new AudioBufferData(Rate, [ramp[..4]]));
        fromEnd.Param("playbackRate")!.Value = -1;
        fromEnd.Connect(plain.Destination, 0, 0);
        fromEnd.Start(0, 10 / (double)Rate, double.PositiveInfinity);

        // An offset at or past the buffer's duration starts at its end: one silent frame, then the buffer backwards.
        Assert.Equal([0f, 4, 3, 2, 1, 0], plain.RenderOffline(128, TestContext.Current.CancellationToken)[0][..6]);
    }

    [Fact]
    public void A_buffer_source_started_between_two_frames_before_a_quantum_boundary_plays_the_fraction()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.AudioBufferSource);
        source.SetBuffer(new AudioBufferData(Rate, [Enumerable.Range(1, 512).Select(k => (float)k).ToArray()]));
        source.Connect(graph.Destination, 0, 0);
        source.Start(127.75 / (double)Rate, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(256, TestContext.Current.CancellationToken)[0];

        // The first frame, 128, is the first of the next quantum and lies 0.25 frames after the start.
        Assert.Equal(0, output[127]);
        Assert.Equal(1.25f, output[128], 5);
        Assert.Equal(2.25f, output[129], 5);
    }

    [Fact]
    public void A_delay_outputs_the_channel_count_of_the_input_it_reads()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var left = Node(graph, AudioNodeKind.ConstantSource);
        var right = Node(graph, AudioNodeKind.ConstantSource);
        right.Param("offset")!.Value = 0.5f;
        var merger = Node(graph, AudioNodeKind.ChannelMerger, new AudioNodeOptions { Channels = 2 });
        var delay = Node(graph, AudioNodeKind.Delay);
        delay.Param("delayTime")!.Value = 256 / Rate;
        var splitter = Node(graph, AudioNodeKind.ChannelSplitter, new AudioNodeOptions { Channels = 2 });
        left.Connect(merger, 0, 0);
        right.Connect(merger, 0, 1);
        merger.Connect(delay, 0, 0);
        delay.Connect(splitter, 0, 0);
        splitter.Connect(graph.Destination, 1, 0);
        left.Start(0, 0, double.PositiveInfinity);
        right.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(512, TestContext.Current.CancellationToken)[0];

        // While the delay reads frames before its first input it is mono, so the splitter's second output is silent.
        Assert.All(output[..256], v => Assert.Equal(0, v));
        Assert.All(output[384..], v => Assert.Equal(0.5f, v));
    }

    [Fact]
    public void A_delay_delays_by_its_frames_and_a_biquad_lowpass_passes_a_constant()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var delay = Node(graph, AudioNodeKind.Delay);
        delay.Param("delayTime")!.Value = 300 / Rate;
        var filter = Node(graph, AudioNodeKind.BiquadFilter);
        source.Connect(delay, 0, 0);
        delay.Connect(filter, 0, 0);
        filter.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(48000, TestContext.Current.CancellationToken)[0];

        Assert.Equal(0, output[299], 6);
        Assert.Equal(1, output[47999], 3);
    }

    [Fact]
    public void Invalid_iir_coefficients_and_a_lone_channel_merger_count_throw_the_specification_errors()
    {
        using var graph = Engine.CreateGraph(Rate, 1);

        Assert.Equal("InvalidStateError", Assert.Throws<WebAudioException>(() =>
            Node(graph, AudioNodeKind.IIRFilter, new AudioNodeOptions { Feedforward = [1], Feedback = [0] })).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<WebAudioException>(() =>
            Node(graph, AudioNodeKind.ChannelMerger, new AudioNodeOptions { Channels = 33 })).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<WebAudioException>(() => Engine.CreateGraph(100, 1)).Name);
    }

    [Fact]
    public void A_convolver_with_a_delayed_impulse_delays_its_input()
    {
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.AudioBufferSource);
        source.SetBuffer(new AudioBufferData(Rate, [[1]]));
        var convolver = Node(graph, AudioNodeKind.Convolver);
        convolver.SetNumber("normalize", 0);
        var impulse = new float[300];
        impulse[200] = 0.5f;
        convolver.SetBuffer(new AudioBufferData(Rate, [impulse]));
        source.Connect(convolver, 0, 0);
        convolver.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(512, TestContext.Current.CancellationToken)[0];

        Assert.Equal(0.5f, output[200], 5);
        Assert.Equal(0, output[199], 5);
        Assert.Equal(0, output[201], 5);
    }

    [Fact]
    public void A_wav_file_decodes_to_its_samples()
    {
        short[] samples = [0, 16384, -32768];
        var data = samples.SelectMany(BitConverter.GetBytes).ToArray();
        var header = new List<byte>();
        header.AddRange("RIFF"u8.ToArray());
        header.AddRange(BitConverter.GetBytes(36 + data.Length));
        header.AddRange("WAVEfmt "u8.ToArray());
        header.AddRange(BitConverter.GetBytes(16));
        header.AddRange(BitConverter.GetBytes((short)1));
        header.AddRange(BitConverter.GetBytes((short)1));
        header.AddRange(BitConverter.GetBytes(48000));
        header.AddRange(BitConverter.GetBytes(96000));
        header.AddRange(BitConverter.GetBytes((short)2));
        header.AddRange(BitConverter.GetBytes((short)16));
        header.AddRange("data"u8.ToArray());
        header.AddRange(BitConverter.GetBytes(data.Length));
        header.AddRange(data);

        var decoded = Engine.Decode(header.ToArray(), 48000);

        Assert.NotNull(decoded);
        Assert.Equal([0f, 0.5f, -1f], decoded.Channels[0]);
        Assert.Null(Engine.Decode("not audio"u8, 48000));
    }

    // The graph of the ticket's real-time check (50 nodes): it renders interleaved stereo quanta with sound on both channels.
    // Its CPU time per quantum is measured outside the test run (the pull request names it), never asserted here.
    [Fact]
    public void A_graph_of_50_nodes_renders_interleaved_stereo_quanta()
    {
        using var graph = Engine.CreateGraph(Rate, 2);
        // The destination, one mix and 12 chains of oscillator, filter, gain and panner: 50 nodes.
        var mix = Node(graph, AudioNodeKind.Gain);
        mix.Connect(graph.Destination, 0, 0);
        for (var i = 0; i < 12; i++)
        {
            var oscillator = Node(graph, AudioNodeKind.Oscillator);
            oscillator.SetText("type", i % 2 == 0 ? "sawtooth" : "square");
            var filter = Node(graph, AudioNodeKind.BiquadFilter);
            var gain = Node(graph, AudioNodeKind.Gain);
            var panner = Node(graph, AudioNodeKind.StereoPanner);
            oscillator.Connect(filter, 0, 0);
            filter.Connect(gain, 0, 0);
            gain.Connect(panner, 0, 0);
            panner.Connect(mix, 0, 0);
            oscillator.Start(0, 0, double.PositiveInfinity);
        }

        var buffer = new float[IAudioGraph.Quantum * 2 * 4];
        graph.Render(buffer);

        Assert.Equal(4 * IAudioGraph.Quantum, graph.RenderedFrames);
        Assert.Contains(buffer.Where((_, i) => i % 2 == 0), v => v != 0);
        Assert.Contains(buffer.Where((_, i) => i % 2 == 1), v => v != 0);
        Assert.All(buffer, v => Assert.True(float.IsFinite(v)));
    }
}
