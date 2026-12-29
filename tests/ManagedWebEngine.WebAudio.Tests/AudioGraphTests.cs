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
    public void A_parameter_with_an_input_reads_its_intrinsic_value()
    {
        // Web Audio 1.6.3: value is the intrinsic value; the input only adds to the computed value (biquad-automation reads it).
        using var graph = Engine.CreateGraph(Rate, 1);
        var modulation = Node(graph, AudioNodeKind.ConstantSource);
        modulation.Param("offset")!.Value = 100;
        var gain = Node(graph, AudioNodeKind.Gain);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        source.Connect(gain, 0, 0);
        gain.Connect(graph.Destination, 0, 0);
        modulation.Connect(gain.Param("gain")!, 0);
        source.Start(0, 0, double.PositiveInfinity);
        modulation.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(128, TestContext.Current.CancellationToken);

        Assert.Equal(101, output[0][0]);
        Assert.Equal(1, gain.Param("gain")!.Value);
    }

    [Fact]
    public void A_linear_ramp_on_a_parameter_and_on_its_input_give_the_same_floats()
    {
        // As Chrome, the ramp is value1 + x * (value2 - value1) in float, so 1 + ramp(0 -> 1) is ramp(1 -> 2) bit for bit.
        using var graph = Engine.CreateGraph(8000, 2);
        var reference = Node(graph, AudioNodeKind.ConstantSource);
        reference.Param("offset")!.SetValueAtTime(1, 0);
        reference.Param("offset")!.LinearRampToValueAtTime(2, 0.25);
        var tested = Node(graph, AudioNodeKind.ConstantSource);
        var modulation = Node(graph, AudioNodeKind.ConstantSource);
        modulation.Param("offset")!.SetValueAtTime(0, 0);
        modulation.Param("offset")!.LinearRampToValueAtTime(1, 0.25);
        modulation.Connect(tested.Param("offset")!, 0);
        var merger = Node(graph, AudioNodeKind.ChannelMerger, new AudioNodeOptions { Channels = 2 });
        reference.Connect(merger, 0, 0);
        tested.Connect(merger, 0, 1);
        merger.Connect(graph.Destination, 0, 0);
        foreach (var node in new[] { reference, tested, modulation })
        {
            node.Start(0, 0, double.PositiveInfinity);
        }

        var output = graph.RenderOffline(2000, TestContext.Current.CancellationToken);

        Assert.Equal(output[0], output[1]);
    }

    [Fact]
    public void A_ramp_shorter_than_the_smallest_float_starts_from_its_first_value_without_NaN()
    {
        // As WPT's audioparam-close: 1 / 1.4e-45 overflows a float, and 0 * infinity would be NaN.
        using var graph = Engine.CreateGraph(65536, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        source.Param("offset")!.SetValueAtTime(10, 0);
        source.Param("offset")!.LinearRampToValueAtTime(float.MaxValue, 1.401298464324817e-45);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(128, TestContext.Current.CancellationToken)[0];

        Assert.Equal(10, output[0]);
        Assert.All(output[1..], v => Assert.Equal(float.MaxValue, v));
    }

    [Fact]
    public void A_value_curve_may_start_at_the_time_of_another_event_but_not_inside_another_curve()
    {
        // Web Audio 1.6.2, as WPT's audioparam-setValueCurve-exceptions and event-insertion.
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.LinearRampToValueAtTime(0, 128 / (double)Rate);
        offset.SetValueCurveAtTime([3, 4], 128 / (double)Rate, 128 / (double)Rate);
        Assert.Equal("NotSupportedError", Assert.Throws<WebAudioException>(() =>
            offset.SetValueCurveAtTime([1, 2], 128 / (double)Rate, 64 / (double)Rate)).Name);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(384, TestContext.Current.CancellationToken)[0];

        Assert.Equal(3, output[128]);
        Assert.Equal(4, output[256]);
    }

    [Fact]
    public void Cancelling_scheduled_values_inside_a_running_value_curve_removes_the_curve()
    {
        // As WPT's cancel-scheduled-values: the curve from frame 128 is cancelled at frame 160, the value set with it stays.
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueAtTime(0.5f, 0);
        offset.SetValueAtTime(1.5f, 128 / (double)Rate);
        offset.SetValueCurveAtTime([1, -1], 128 / (double)Rate, 128 / (double)Rate);
        offset.SetValueAtTime(99, 256 / (double)Rate);
        offset.CancelScheduledValues(160 / (double)Rate);
        offset.SetValueAtTime(3, 192 / (double)Rate);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(384, TestContext.Current.CancellationToken)[0];

        Assert.Equal(0.5f, output[127]);
        Assert.Equal(1.5f, output[128]);
        Assert.Equal(1.5f, output[191]);
        Assert.Equal(3, output[383]);
    }

    [Fact]
    public void Cancel_and_hold_at_the_start_of_a_value_curve_holds_the_value_before_it()
    {
        // As WPT's audioparam-cancel-and-hold, "cancel setValueCurve now".
        using var graph = Engine.CreateGraph(Rate, 1);
        var source = Node(graph, AudioNodeKind.ConstantSource);
        var offset = source.Param("offset")!;
        offset.SetValueAtTime(0.5f, 0);
        offset.SetValueCurveAtTime([-1, 1], 128 / (double)Rate, 128 / (double)Rate);
        offset.CancelAndHoldAtTime(128 / (double)Rate);
        source.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(384, TestContext.Current.CancellationToken)[0];

        Assert.All(output, v => Assert.Equal(0.5f, v));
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
    public void A_panner_follows_a_position_that_changes_within_a_quantum_sample_by_sample()
    {
        // As WPT's test-pannernode-automation: the source moves from the left to the right at frame 1111, inside a quantum.
        const float rate = 44100;
        using var graph = Engine.CreateGraph(rate, 2);
        var oscillator = Node(graph, AudioNodeKind.Oscillator);
        var panner = Node(graph, AudioNodeKind.Panner);
        panner.Param("positionX")!.Value = -1;
        panner.Param("positionY")!.Value = -1;
        panner.Param("positionZ")!.Value = 1;
        panner.Param("positionX")!.SetValueAtTime(1, 1111 / rate);
        oscillator.Connect(panner, 0, 0);
        panner.Connect(graph.Destination, 0, 0);
        oscillator.Start(0, 0, double.PositiveInfinity);

        var output = graph.RenderOffline(2048, TestContext.Current.CancellationToken);

        for (var i = 1; i < 2048; i++)
        {
            var left = Math.Abs(output[0][i]) > Math.Abs(output[1][i]);
            Assert.True(i < 1111 == left, $"frame {i}");
        }
    }

    [Fact]
    public void The_panner_pans_a_stereo_source_on_the_unit_circle_within_the_error_Chrome_allows()
    {
        // As WPT's panner-equalpower-stereo: with the azimuth in float a source near a hard pan was off by 1.19e-6.
        const float rate = 32768;
        var maxError = 0.0;
        for (var k = 0; k < 100; k++)
        {
            using var graph = Engine.CreateGraph(rate, 2);
            var source = Node(graph, AudioNodeKind.AudioBufferSource);
            source.SetBuffer(new AudioBufferData(rate, [[1], [1]]));
            var panner = Node(graph, AudioNodeKind.Panner);
            panner.SetText("distanceModel", "linear");
            var angle = Math.PI / 99 * k;
            panner.Param("positionX")!.Value = (float)Math.Cos(angle);
            panner.Param("positionZ")!.Value = (float)Math.Sin(angle);
            source.Connect(panner, 0, 0);
            panner.Connect(graph.Destination, 0, 0);
            source.Start(0, 0, double.PositiveInfinity);

            var output = graph.RenderOffline(128, TestContext.Current.CancellationToken);

            var azimuth = 90 - angle * 180 / Math.PI;
            var x = azimuth <= 0 ? (azimuth + 90) / 90 : azimuth / 90;
            var left = (azimuth <= 0 ? 1 : 0) + Math.Cos(x * Math.PI / 2);
            var right = (azimuth <= 0 ? 0 : 1) + Math.Sin(x * Math.PI / 2);
            maxError = Math.Max(maxError, Math.Max(Math.Abs(output[0][0] - left), Math.Abs(output[1][0] - right)));
        }

        Assert.True(maxError <= 1.1597e-6, $"max error {maxError}");
    }

    [Fact]
    public void The_HRTF_panner_renders_from_the_first_quantum_by_azimuth_and_elevation()
    {
        // The measured responses: above and below differ (WPT's offline-hrtf-active-immediately), and a source on the right
        // reaches the right ear louder than the left.
        float[][] Render(float x, float y, float z)
        {
            using var graph = Engine.CreateGraph(44100, 2);
            var source = Node(graph, AudioNodeKind.AudioBufferSource);
            source.SetBuffer(new AudioBufferData(44100, [[1]]));
            var panner = Node(graph, AudioNodeKind.Panner);
            panner.SetText("panningModel", "HRTF");
            panner.Param("positionX")!.Value = x;
            panner.Param("positionY")!.Value = y;
            panner.Param("positionZ")!.Value = z;
            source.Connect(panner, 0, 0);
            panner.Connect(graph.Destination, 0, 0);
            source.Start(0, 0, double.PositiveInfinity);
            return graph.RenderOffline(512, TestContext.Current.CancellationToken);
        }

        static double Energy(float[] channel) => channel.Sum(v => (double)v * v);

        var up = Render(0, 1, -1);
        var down = Render(0, -1, -1);
        var right = Render(1, 0, 0);

        Assert.Contains(up[0][..128], v => v != 0);
        Assert.NotEqual(up[0], down[0]);
        Assert.True(Energy(right[1]) > 2 * Energy(right[0]), $"right {Energy(right[1])}, left {Energy(right[0])}");
        // The response rings on after the one-frame impulse, then the tail ends.
        Assert.Contains(right[1][1..256], v => v != 0);
        Assert.All(right[1][300..], v => Assert.Equal(0, v));
    }

    [Fact]
    public void The_HRTF_panner_is_silent_again_once_its_response_has_rung_out()
    {
        // So the nodes after it see the silence and end their own tails (no convolution of silence forever).
        using var graph = Engine.CreateGraph(44100, 2);
        var source = Node(graph, AudioNodeKind.AudioBufferSource);
        source.SetBuffer(new AudioBufferData(44100, [[1]]));
        var panner = Node(graph, AudioNodeKind.Panner);
        panner.SetText("panningModel", "HRTF");
        panner.Param("positionX")!.Value = 1;
        source.Connect(panner, 0, 0);
        panner.Connect(graph.Destination, 0, 0);
        source.Start(0, 0, double.PositiveInfinity);

        graph.RenderOffline(128, TestContext.Current.CancellationToken);
        Assert.False(((AudioNode)panner).Pull(0).Silent);
        graph.RenderOffline(512, TestContext.Current.CancellationToken);
        Assert.True(((AudioNode)panner).Pull(0).Silent);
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
