using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Media Capture and Streams and WebCodecs of the own engine (#1578): the JavaScript Jint runs, over the test host's camera
/// and its "vp8" codec.
/// </summary>
public sealed class MediaCaptureAndWebCodecsTests
{
    private static string Run(string script, TestHost host, bool secure = true)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document, SecureContext = secure });
        var result = realm.Evaluate(new ScriptSource(script, "media-capture.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void GetUserMedia_gives_a_stream_of_the_host_tracks_that_a_video_shows()
    {
        var host = new TestHost();
        Assert.Equal("true|videoinput:Test camera,audioinput:Test microphone|true|MediaStream|1|Test camera|live|640|ended|false"
            + "|TypeError|OverconstrainedError:width|true", Run("""
            console.log(navigator.mediaDevices instanceof MediaDevices);
            (async () => {
              const devices = await navigator.mediaDevices.enumerateDevices();
              console.log(devices.map(d => d.kind + ':' + d.label).join(','));
              console.log(devices[0] instanceof InputDeviceInfo);
              const stream = await navigator.mediaDevices.getUserMedia({ video: { width: 640 } });
              console.log(Object.prototype.toString.call(stream).slice(8, -1));
              console.log(stream.getVideoTracks().length);
              const [track] = stream.getTracks();
              console.log(track.label);
              console.log(track.readyState);
              console.log(track.getSettings().width);
              const video = document.createElement('video');
              video.srcObject = stream;
              track.stop();
              console.log(track.readyState);
              console.log(stream.active);
              video.srcObject = null;
              await navigator.mediaDevices.getUserMedia({}).catch(e => console.log(e.name));
              const error = new OverconstrainedError('width', 'too wide');
              console.log(error.name + ':' + error.constraint);
              console.log(error instanceof DOMException);
            })();
            """, host));
        Assert.Equal(["getUserMedia {\"audio\":false,\"video\":{\"width\":640}}", "track cam-1 describe", "srcObject video cam-1",
            "track cam-1 describe", "track cam-1 stop", "srcObject video none"], host.Calls);
    }

    [Fact]
    public void Codecs_chunks_and_frames_work_on_the_host_codec()
    {
        var host = new TestHost();
        Assert.Equal("true,false|TypeError|key,1000,4|1,2,3,4|configured|RGBX,1,1,4|BGRX,1,1,1000,500|10,20,30,255|0|null"
            + "|f32,2,3|0.5|closed", Run("""
            (async () => {
              console.log([(await VideoDecoder.isConfigSupported({ codec: 'vp8' })).supported,
                (await VideoDecoder.isConfigSupported({ codec: 'avc1.42001E' })).supported].join());
              await VideoDecoder.isConfigSupported({ codec: '' }).catch(e => console.log(e.name));
              const chunk = new EncodedVideoChunk({ type: 'key', timestamp: 1000, duration: 500, data: new Uint8Array([10, 20, 30, 40, 50]).subarray(0, 4) });
              console.log([chunk.type, chunk.timestamp, chunk.byteLength].join());
              const copy = new Uint8Array(4);
              new EncodedVideoChunk({ type: 'delta', timestamp: 0, data: new Uint8Array([1, 2, 3, 4]) }).copyTo(copy);
              console.log(copy.join());
              const frames = [];
              const decoder = new VideoDecoder({ output: f => frames.push(f), error: e => console.log('error ' + e.name) });
              decoder.configure({ codec: 'vp8' });
              console.log(decoder.state);
              const own = new VideoFrame(new Uint8Array([1, 2, 3, 4]), { format: 'RGBX', codedWidth: 1, codedHeight: 1, timestamp: 4 });
              console.log([own.format, own.codedWidth, own.codedHeight, own.timestamp].join());
              decoder.decode(chunk);
              await decoder.flush();
              const [frame] = frames;
              console.log([frame.format, frame.codedWidth, frame.codedHeight, frame.timestamp, frame.duration].join());
              const pixels = new Uint8Array(frame.allocationSize());
              await frame.copyTo(pixels);
              console.log([...pixels.subarray(0, 3), 255].join());
              console.log(decoder.decodeQueueSize);
              frame.close();
              console.log(frame.format);
              const audio = new AudioData({ format: 'f32', sampleRate: 48000, numberOfFrames: 3, numberOfChannels: 2, timestamp: 0,
                data: new Float32Array([0.5, -0.5, 0, 0, 0.25, 0.25]) });
              console.log([audio.format, audio.numberOfChannels, audio.numberOfFrames].join());
              const sample = new Float32Array(1);
              audio.copyTo(sample, { planeIndex: 0, frameCount: 1, format: 'f32-planar' });
              console.log(sample[0]);
              decoder.close();
              console.log(decoder.state);
            })();
            """, host));
    }

    [Fact]
    public void VideoFrame_copyTo_converts_to_the_format_of_its_options_with_alpha_255_from_an_opaque_format()
    {
        // #1647: BGRX to BGRA kept the X byte (65) as alpha; another format of the options was not converted at all.
        Assert.Equal("128|255|65,65,65,255|0/32|1,2,3,255|3,2,1,4|NotSupportedError|NotSupportedError|TypeError", Run("""
            (async () => {
              const bgrx = new VideoFrame(new Uint8Array(8 * 4 * 4).fill(0x41), { format: 'BGRX', codedWidth: 8, codedHeight: 4, timestamp: 0 });
              const bgra = new Uint8Array(bgrx.allocationSize({ format: 'BGRA' }));
              const layout = await bgrx.copyTo(bgra, { format: 'BGRA' });
              const rgbx = new VideoFrame(new Uint8Array([1, 2, 3, 4]), { format: 'RGBX', codedWidth: 1, codedHeight: 1, timestamp: 0 });
              const rgba = new Uint8Array(4);
              await rgbx.copyTo(rgba, { format: 'RGBA' });
              const swapped = new Uint8Array(4);
              await new VideoFrame(new Uint8Array([1, 2, 3, 4]), { format: 'RGBA', codedWidth: 1, codedHeight: 1, timestamp: 0 }).copyTo(swapped, { format: 'BGRX' });
              let unsupported;
              try { rgbx.allocationSize({ format: 'I420' }); } catch (e) { unsupported = e.name; }
              return [bgra.length, bgra[3], bgra.subarray(124).join(), layout[0].offset + '/' + layout[0].stride, rgba.join(), swapped.join(),
                unsupported, await rgbx.copyTo(rgba, { format: 'NV12' }).catch(e => e.name), await rgbx.copyTo(rgba, { format: 'XYZ' }).catch(e => e.name)].join('|');
            })().then(console.log);
            """, new TestHost()));
    }

    [Fact]
    public void WebCodecs_is_only_in_a_secure_context()
    {
        Assert.Equal("undefined|undefined|object", Run("""
            console.log(typeof VideoDecoder);
            console.log(typeof VideoFrame);
            console.log(typeof navigator.mediaDevices);
            """, new TestHost(), secure: false));
    }
}
