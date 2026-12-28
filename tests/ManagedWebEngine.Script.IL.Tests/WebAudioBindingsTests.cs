using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Web Audio in the own engine (#1579): the JavaScript Jint runs, over the managed renderer's graph.</summary>
public sealed class WebAudioBindingsTests
{
    private static string Run(string script, TestHost host)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html"));
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "web-audio.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void An_offline_context_renders_its_graph()
    {
        var host = new TestHost { WebAudio = new ManagedWebAudioEngine() };
        Assert.Equal("function|1|128|8000|0.5|gain|1|1|object|0.5|0.5|Float32Array|IndexSizeError|RangeError", Run("""
            console.log(typeof AudioContext);
            const context = new OfflineAudioContext(1, 128, 8000);
            console.log(context.destination.channelCount);
            console.log(context.length);
            console.log(context.sampleRate);
            const source = new ConstantSourceNode(context);
            const gain = context.createGain();
            gain.gain.value = 0.5;
            console.log(gain.gain.value);
            console.log(gain instanceof GainNode ? 'gain' : 'other');
            console.log(gain.numberOfInputs);
            console.log(gain.numberOfOutputs);
            source.connect(gain).connect(context.destination);
            source.start();
            context.startRendering().then(buffer => {
              console.log(typeof buffer);
              const samples = buffer.getChannelData(0);
              console.log(samples[0]);
              console.log(samples[127]);
              console.log(samples.constructor.name);
              try { buffer.getChannelData(5); } catch (e) { console.log(e.name); }
              try { gain.gain.exponentialRampToValueAtTime(0, 1); } catch (e) { console.log(e.name); }
            }, e => console.log('rejected ' + e));
            """, host));
    }

    [Fact]
    public void An_audio_context_follows_the_hosts_state()
    {
        var host = new TestHost { WebAudio = new ManagedWebAudioEngine() };
        Assert.Equal("suspended|44100|0.01|0.02|0.25|2|statechange running|resumed running|statechange suspended|suspended|statechange closed|closed|InvalidStateError", Run("""
            const context = new AudioContext({ sampleRate: 44100 });
            console.log(context.state);
            console.log(context.sampleRate);
            console.log(context.baseLatency);
            console.log(context.outputLatency);
            console.log(context.currentTime);
            console.log(context.destination.channelCount);
            context.onstatechange = () => console.log('statechange ' + context.state);
            context.resume()
              .then(() => console.log('resumed ' + context.state))
              .then(() => context.suspend())
              .then(() => console.log(context.state))
              .then(() => context.close())
              .then(() => console.log(context.state))
              .then(() => context.resume())
              .catch(e => console.log(e.name));
            """, host));
    }

    [Fact]
    public void Without_the_hosts_audio_a_context_cannot_be_made()
    {
        Assert.Equal("function|NotSupportedError", Run("""
            console.log(typeof OfflineAudioContext);
            try { new OfflineAudioContext(1, 128, 8000); } catch (e) { console.log(e.name); }
            """, new TestHost()));
    }
}
