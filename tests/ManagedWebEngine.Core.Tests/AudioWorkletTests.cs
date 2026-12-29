using System.Globalization;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// AudioWorklet and the MediaStream sources of Web Audio through the real stack (#1511): a worklet level meter on the test
/// microphone (getUserMedia, MediaStreamAudioSourceNode, the processor's port both ways), and a processor with an endless loop
/// that the script limits stop while another page's context renders on, the MediaStream destination and the media element
/// source. The test audio outputs take frames only when the test plays them, so every rendering step is the test's. Each runs
/// on Jint and on the own engine (Script.IL, #1571), which run the same JavaScript, so both give the same answers.
/// </summary>
public sealed class AudioWorkletTests
{
    private static readonly PageId Page = new(1);

    private static Script.IScriptEngine? Engine(string engine) => engine == "il" ? new Script.IL.ILScriptEngine() : null;

    private const string Module = """
        registerProcessor('meter', class extends AudioWorkletProcessor {
          static get parameterDescriptors() { return [{ name: 'gain', defaultValue: 1, minValue: 0, maxValue: 2, automationRate: 'k-rate' }]; }
          constructor(options) {
            super();
            this.every = options.processorOptions.every;
            this.count = 0;
            this.max = 0;
            this.port.onmessage = (e) => this.port.postMessage({ echo: e.data, rate: sampleRate });
          }
          process(inputs, outputs, parameters) {
            const channel = inputs[0][0];
            if (channel) {
              let sum = 0;
              for (const sample of channel) sum += sample * sample;
              this.max = Math.max(this.max, Math.sqrt(sum / channel.length) * parameters.gain[0]);
            }
            if (++this.count % this.every === 0) this.port.postMessage({ level: this.max, frame: currentFrame });
            return true;
          }
        });
        registerProcessor('hang', class extends AudioWorkletProcessor {
          constructor() { super(); this.hang = false; this.port.onmessage = () => { this.hang = true; this.port.postMessage('armed'); }; }
          process(inputs, outputs) {
            while (this.hang) {}
            for (const channel of outputs[0]) channel.fill(0.5);
            return true;
          }
        });
        """;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_worklet_level_meter_on_the_test_microphone_reports_its_level_through_its_port(string engine)
    {
        var capture = new TestCaptureBackend { MicrophoneLevel = 0.5f };
        // A meeting tile as Jitsi shows one: the participant's name and a level indicator the worklet's messages drive.
        await using var session = await MediaTests.Session.OpenAsync("""
            <div style='margin:20px;width:320px;height:180px;background:#292a2f;border-radius:8px;position:relative;font:16px sans-serif;color:#fff'>
              <div style='position:absolute;left:12px;bottom:12px'>Test microphone</div>
              <div id='bars' style='position:absolute;right:12px;bottom:12px;width:44px;height:40px'></div>
            </div>
            <script>
              const bars = document.getElementById('bars');
              for (let i = 0; i < 5; i++) bars.insertAdjacentHTML('beforeend', `<i style='position:absolute;bottom:0;left:${i * 9}px;width:6px;height:4px;background:#1ec26a;border-radius:3px'></i>`);
              window.showLevel = (level) => [...bars.children].forEach((bar, i) => bar.style.height = Math.max(4, Math.round(40 * Math.min(1, level * 2) * (1 - Math.abs(i - 2) * 0.3))) + 'px');
            </script>
            """, capture: capture, scripts: [("/meter.js", Module)], script: Engine(engine));
        await session.ClickAsync(new Primitives.Point(50, 50));
        await session.EvaluateAsync("void navigator.mediaDevices.getUserMedia({ audio: true }).then(s => window.stream = s, e => window.stream = e.name)");
        var asked = await session.NextMessageAsync<PermissionRequested>();
        await session.SendAsync(new PermissionAnswered(Page, asked.RequestId, true, [PermissionState.Prompt], [asked.Devices![0]]));
        Assert.Equal("true", await session.WaitForAsync("String(window.stream instanceof MediaStream)", "true"));

        await session.EvaluateAsync("""
            window.levels = [];
            window.replies = [];
            (async () => {
              window.ctx = new AudioContext();
              await ctx.audioWorklet.addModule('/meter.js');
              const node = new AudioWorkletNode(ctx, 'meter', { numberOfOutputs: 0, processorOptions: { every: 4 } });
              node.port.onmessage = (e) => {
                ('level' in e.data ? levels : replies).push(e.data);
                if ('level' in e.data) showLevel(Math.max(...levels.map(l => l.level)));
              };
              node.port.postMessage('ping');
              ctx.createMediaStreamSource(stream).connect(node);
              window.ready = [ctx.state, node.numberOfInputs, node.numberOfOutputs, [...node.parameters.keys()].join(), node.parameters.get('gain').value].join('|');
            })().catch(e => window.ready = e.name + ': ' + e.message);
            0
            """);
        Assert.Equal("running|1|0|gain|1", await session.WaitForAsync("window.ready ?? ''", "running|1|0|gain|1"));

        // The microphone's blocks go in as the output takes the rendered quanta; the meter's maximum arrives on the main thread.
        var output = session.Backend.AudioOutputs.Single();
        string level;
        do
        {
            capture.PushFrames();
            output.Play(4096);
            level = await session.EvaluateAsync("Math.max(0, ...levels.map(l => l.level))");
        }
        while (level != "0.5");

        // The tile's middle bar is full height (40px) at a level of 0.5, drawn in green.
        Assert.Equal("40px", await session.WaitForAsync("bars.children[2].style.height", "40px"));

        Assert.Equal("\"ping|48000\"", await session.EvaluateAsync("replies.map(r => r.echo + '|' + r.rate).join()"));
        Assert.Equal("true", await session.EvaluateAsync("levels.every((l, i) => l.frame % 128 === 0 && (i === 0 || l.frame > levels[i - 1].frame))"));

        // A name the scope did not register, and options the node cannot have.
        Assert.Equal("\"InvalidStateError|NotSupportedError|IndexSizeError\"", await session.EvaluateAsync("""
            [() => new AudioWorkletNode(ctx, 'nothing'), () => new AudioWorkletNode(ctx, 'meter', { numberOfInputs: 0, numberOfOutputs: 0 }),
             () => new AudioWorkletNode(ctx, 'meter', { numberOfOutputs: 2, outputChannelCount: [1] })]
              .map(f => { try { f(); return 'none'; } catch (e) { return e.name; } }).join('|')
            """));
    }

    [Fact]
    public async Task The_demo_sample_shows_the_test_microphones_level_in_its_meeting_tile()
    {
        // The demo's AudioWorklet sample (#1511), the page a tester opens, with its level meter, on the test microphone.
        var folder = Path.Combine(AppContext.BaseDirectory, "Samples");
        var capture = new TestCaptureBackend { MicrophoneLevel = 0.5f };
        await using var session = await MediaTests.Session.OpenAsync(await File.ReadAllTextAsync(Path.Combine(folder, "AudioWorkletSample.html"),
            TestContext.Current.CancellationToken), capture: capture,
            scripts: [("/AudioWorkletSample.js", await File.ReadAllTextAsync(Path.Combine(folder, "AudioWorkletSample.js"), TestContext.Current.CancellationToken))]);
        await session.ClickAsync(new Primitives.Point(5, 5));
        await session.EvaluateAsync("startMicrophone(); 0");
        var asked = await session.NextMessageAsync<PermissionRequested>();
        await session.SendAsync(new PermissionAnswered(Page, asked.RequestId, true, [PermissionState.Prompt], [asked.Devices![0]]));
        Assert.Equal("Microphone", await session.WaitForAsync("document.getElementById('name').textContent", "Microphone"));

        // The microphone's blocks go in as the output takes the rendered quanta, until the meter reports the level of 0.5. The
        // sample shows the last level, not the largest: 9 blocks of 480 frames cover the 4096 frames the output takes, so every
        // quantum carries the microphone's sound and every level after the first is 0.5 (with fewer, the windows without sound
        // report 0 and the bars fall back to 4px).
        var output = session.Backend.AudioOutputs.Single();
        string level;
        do
        {
            for (var block = 0; block < 9; block++)
            {
                capture.PushFrames();
            }

            output.Play(4096);
            level = await session.EvaluateAsync("Math.max(0, ...levels)");
        }
        while (level != "0.5");

        // The tile's middle bar is full height (40px) in green; a new frame after scrolling the tile into view.
        Assert.Equal("40px", await session.WaitForAsync("bars.children[2].style.height", "40px"));
        var point = await session.EvaluateAsync("""
            document.querySelector('.tile').scrollIntoView();
            (() => { const r = bars.children[2].getBoundingClientRect(); return [Math.round(r.left + 3), Math.round(r.bottom - 2)].join(); })()
            """);
        var (pixels, stride) = await session.ScreenshotAsync("audioworklet-level-meter.png");
        var (x, y) = (int.Parse(point.Trim('"').Split(',')[0], CultureInfo.InvariantCulture), int.Parse(point.Trim('"').Split(',')[1], CultureInfo.InvariantCulture));
        var bar = y * stride + x * 4;
        Assert.Equal(((byte)0x6a, (byte)0xc2, (byte)0x1e), (pixels[bar], pixels[bar + 1], pixels[bar + 2]));
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_processor_with_an_endless_loop_is_stopped_by_the_limits_while_another_page_keeps_playing(string engine)
    {
        // A short time limit, so the test waits little; the stop itself is the realm's time limit as for any script.
        await using var session = await MediaTests.Session.OpenAsync("<p style='height:200px'>hang</p>", scripts: [("/hang.js", Module)],
            limits: new Script.ScriptLimits { Timeout = TimeSpan.FromSeconds(3) }, script: Engine(engine));

        // Another page of the engine plays a tone in its own context.
        var otherPage = new PageId(2);
        await session.OpenPageAsync(otherPage);
        await session.ClickAsync(new Primitives.Point(50, 50), otherPage);
        Assert.Equal("\"running\"", await session.EvaluateAsync("""
            window.other = new AudioContext();
            const tone = new ConstantSourceNode(other, { offset: 0.25 });
            tone.connect(other.destination);
            tone.start();
            other.state
            """, otherPage));

        await session.ClickAsync(new Primitives.Point(50, 50));
        await session.EvaluateAsync("""
            (async () => {
              window.ctx = new AudioContext();
              await ctx.audioWorklet.addModule('/hang.js');
              const node = new AudioWorkletNode(ctx, 'hang');
              node.onprocessorerror = () => window.error = 'processorerror';
              node.port.onmessage = (e) => window.armed = e.data;
              node.connect(ctx.destination);
              window.node = node;
              window.ready = 'yes';
            })().catch(e => window.ready = e.name);
            0
            """);
        Assert.Equal("yes", await session.WaitForAsync("window.ready ?? ''", "yes"));
        var outputs = session.Backend.AudioOutputs;
        var (other, hanging) = (outputs[0], outputs[1]);

        // The test output takes at most 4096 frames that are not played yet, and Play only plays what it holds, so every step
        // below waits for the frames the output can take and the counts are exact. First 4096 frames of the processor's sound.
        Assert.True(SpinWait.SpinUntil(() => hanging.ReceivedFrames == 4096, TimeSpan.FromSeconds(30)), "The worklet's context did not render.");
        hanging.Play(4096);
        Assert.True(SpinWait.SpinUntil(() => hanging.ReceivedFrames == 8192, TimeSpan.FromSeconds(30)), "The worklet's context did not render.");
        var channels = hanging.Format.Channels;
        Assert.All(hanging.Received[(4096 * channels)..], sample => Assert.Equal(0.5f, sample));

        // Armed (the processor got the message), so the next quantum runs the endless loop; meanwhile the other page plays on.
        await session.EvaluateAsync("node.port.postMessage('hang'); 0");
        Assert.Equal("armed", await session.WaitForAsync("window.armed ?? ''", "armed"));
        hanging.Play(4096);
        var before = other.ReceivedFrames;
        other.Play(4096);
        Assert.True(SpinWait.SpinUntil(() => other.ReceivedFrames > before, TimeSpan.FromSeconds(30)), "The other page's context stopped rendering.");
        Assert.Equal("\"running\"", await session.EvaluateAsync("other.state", otherPage));
        Assert.Equal(0.25f, other.Received[^1]);

        // The limit stops process(): processorerror, and the context renders every frame the output takes from then on, the
        // node silent: the 4096 frames played around the stop, then 4096 more.
        Assert.Equal("processorerror", await session.WaitForAsync("window.error ?? ''", "processorerror"));
        Assert.True(SpinWait.SpinUntil(() => hanging.ReceivedFrames == 12288, TimeSpan.FromSeconds(30)),
            $"The context stopped after the limit at {hanging.ReceivedFrames} frames.");
        hanging.Play(4096);
        Assert.True(SpinWait.SpinUntil(() => hanging.ReceivedFrames == 16384, TimeSpan.FromSeconds(30)),
            $"The context stopped after the limit at {hanging.ReceivedFrames} frames.");
        Assert.All(hanging.Received[(8192 * channels)..], sample => Assert.Equal(0f, sample));
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_stream_destination_carries_what_its_context_renders_into_a_stream_source_of_another_context(string engine)
    {
        await using var session = await MediaTests.Session.OpenAsync("<p style='height:200px'>destination</p>", script: Engine(engine));
        await session.ClickAsync(new Primitives.Point(50, 50));
        Assert.Equal("\"audio|live|1|0|true\"", await session.EvaluateAsync("""
            window.sending = new AudioContext();
            const tone = new ConstantSourceNode(sending, { offset: 0.25 });
            const destination = sending.createMediaStreamDestination({ channelCount: 1 });
            tone.connect(destination);
            tone.start();
            window.receiving = new AudioContext();
            receiving.createMediaStreamSource(destination.stream).connect(receiving.destination);
            const track = destination.stream.getAudioTracks()[0];
            [track.kind, track.readyState, destination.numberOfInputs, destination.numberOfOutputs, destination instanceof MediaStreamAudioDestinationNode].join('|')
            """));
        var outputs = session.Backend.AudioOutputs;
        var (sending, receiving) = (outputs[0], outputs[1]);

        // The sending context renders the tone into the track, the receiving one plays the track's sound.
        do
        {
            var rendered = sending.ReceivedFrames;
            sending.Play(4096);
            Assert.True(SpinWait.SpinUntil(() => sending.ReceivedFrames > rendered, TimeSpan.FromSeconds(30)), "The sending context did not render.");
            receiving.Play(4096);
        }
        while (receiving.Received is not [.., 0.25f]);

        Assert.Equal("\"NotSupportedError\"", await session.EvaluateAsync(
            "(() => { try { sending.createMediaStreamDestination({ channelCount: 0 }); return 'none'; } catch (e) { return e.name; } })()"));
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_media_element_source_takes_the_elements_sound_into_its_graph_instead_of_the_device(string engine)
    {
        await using var session = await MediaTests.Session.OpenAsync("<video id='v' src='/clip.test' width='160' height='90'></video><p style='height:200px'>element</p>", script: Engine(engine));
        await session.ClickAsync(new Primitives.Point(50, 150));
        Assert.Equal("\"true|true|0|1|InvalidStateError|TypeError\"", await session.EvaluateAsync("""
            window.ctx = new AudioContext();
            const video = document.getElementById('v');
            const source = ctx.createMediaElementSource(video);
            source.connect(ctx.destination);
            const name = (f) => { try { f(); return 'none'; } catch (e) { return e.name; } };
            [source instanceof MediaElementAudioSourceNode, source.mediaElement === video, source.numberOfInputs, source.numberOfOutputs,
             name(() => ctx.createMediaElementSource(video)), name(() => new MediaElementAudioSourceNode(ctx, { mediaElement: document.body }))].join('|')
            """));

        // The element's player hands its sound to the engine instead of the device; the context plays it.
        var player = session.Backend.Players.Single();
        Assert.True(SpinWait.SpinUntil(() => player.AudioSink is not null, TimeSpan.FromSeconds(30)), "The player's sound did not go to the graph.");
        var output = session.Backend.AudioOutputs.Single();
        var block = new float[4800];
        Array.Fill(block, 0.5f);
        do
        {
            player.AudioSink!.Write(new Media.AudioSamples(48000, 1, block, 0));
            var rendered = output.ReceivedFrames;
            output.Play(4096);
            Assert.True(SpinWait.SpinUntil(() => output.ReceivedFrames > rendered, TimeSpan.FromSeconds(30)), "The context did not render.");
        }
        while (output.Received is not [.., 0.5f]);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_media_element_source_of_another_origins_resource_without_cors_is_silent(string engine)
    {
        var clip = TestMediaBackend.CreateResource(64, 36, 2, padding: 10_000);
        await using var other = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", clip, ("Content-Type", TestMediaBackend.VideoType)));
        await using var session = await MediaTests.Session.OpenAsync(
            $"<video id='v' src='{other.Url("/clip.test")}' width='160' height='90'></video><p style='height:200px'>element</p>", script: Engine(engine));
        await session.ClickAsync(new Primitives.Point(50, 150));

        // The element read its resource from the other origin without CORS (an opaque answer), then goes into a graph.
        Assert.Equal("1", await session.WaitForAsync("document.getElementById('v').readyState >= 1 ? 1 : 0", "1"));
        await session.EvaluateAsync("window.ctx = new AudioContext(); ctx.createMediaElementSource(document.getElementById('v')).connect(ctx.destination); 0");
        var player = session.Backend.Players.Single();
        Assert.True(SpinWait.SpinUntil(() => player.AudioSink is not null, TimeSpan.FromSeconds(30)), "The player's sound did not go to the graph.");

        // Its sound arrives as in the same-origin case, but the node outputs silence (Web Audio 1.21).
        var output = session.Backend.AudioOutputs.Single();
        var block = new float[4800];
        Array.Fill(block, 0.5f);
        for (var i = 0; i < 3; i++)
        {
            player.AudioSink!.Write(new Media.AudioSamples(48000, 1, block, 0));
            var rendered = output.ReceivedFrames;
            output.Play(4096);
            Assert.True(SpinWait.SpinUntil(() => output.ReceivedFrames > rendered, TimeSpan.FromSeconds(30)), "The context did not render.");
        }

        Assert.All(output.Received, sample => Assert.Equal(0f, sample));
    }
}
