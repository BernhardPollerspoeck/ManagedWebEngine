using System.Text.Json;
using ManagedWebEngine.Media;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// WebCodecs (#1512) through the real stack (Jint bindings, the script host's codecs, the media backend's codec contract) with
/// a deterministic fake codec: "vp8" (video) and "opus" (audio) only, so <c>isConfigSupported</c> reports exactly that. Its
/// decoder turns a chunk into a 2×2 frame of the chunk's first four bytes (BGRA) or into audio of its bytes, and its encoder
/// turns a frame into a chunk of its first pixel (key when asked for and after a configure or flush), keeping timestamps.
/// </summary>
public sealed partial class MediaTests
{
    private const string WebCodecsPage = """
        <canvas id="c" width="80" height="60" style="width:400px;height:300px"></canvas>
        <video id="v" src="/clip.test" style="display:none"></video>
        <script>
          window.run = (async () => {
            const r = {};
            r.supported = [
              (await VideoDecoder.isConfigSupported({ codec: 'vp8' })).supported,
              (await VideoDecoder.isConfigSupported({ codec: 'avc1.42001E' })).supported,
              (await VideoEncoder.isConfigSupported({ codec: 'vp8', width: 2, height: 2 })).supported,
              (await AudioDecoder.isConfigSupported({ codec: 'opus', sampleRate: 48000, numberOfChannels: 1 })).supported];
            try { await VideoDecoder.isConfigSupported({ codec: '' }); } catch (e) { r.invalid = e.name; }

            // Encode two RGBA frames: the timestamps survive, the first chunk is key and carries the decoder config.
            const chunks = [], meta = [];
            const encoder = new VideoEncoder({ output: (c, m) => { chunks.push(c); meta.push(!!m.decoderConfig); }, error: e => r.encoderError = e.name });
            encoder.configure({ codec: 'vp8', width: 2, height: 2 });
            const pixel = (r, g, b) => [r, g, b, 255, r, g, b, 255, r, g, b, 255, r, g, b, 255];
            const first = new VideoFrame(new Uint8Array(pixel(200, 30, 40)), { format: 'RGBA', codedWidth: 2, codedHeight: 2, timestamp: -1000, duration: 33333 });
            const second = new VideoFrame(new Uint8Array(pixel(20, 180, 60)), { format: 'RGBA', codedWidth: 2, codedHeight: 2, timestamp: 32333 });
            encoder.encode(first, { keyFrame: true });
            encoder.encode(second);
            r.encodeQueue = encoder.encodeQueueSize;
            await encoder.flush();
            r.chunks = chunks.map(c => [c.type, c.timestamp, c.duration, c.byteLength]);
            r.meta = meta;

            // Decode them back: frames in order with the same timestamps.
            const frames = [];
            let dequeued = 0;
            const decoder = new VideoDecoder({ output: f => frames.push(f), error: e => r.decoderError = e.name });
            decoder.ondequeue = () => dequeued++;
            r.states = [decoder.state];
            decoder.configure({ codec: 'vp8' });
            r.states.push(decoder.state);
            try { decoder.decode(chunks[1]); } catch (e) { r.keyRequired = e.name; }
            for (const c of chunks) decoder.decode(c);
            await decoder.flush();
            r.frames = frames.map(f => [f.format, f.codedWidth, f.codedHeight, f.timestamp, f.duration]);
            const queueAfterFlush = decoder.decodeQueueSize;
            try { decoder.decode(chunks[1]); } catch (e) { r.keyAfterFlush = e.name; }

            // "dequeue" fires from a task once the queue shrank.
            await new Promise(resolve => setTimeout(resolve, 0));
            r.dequeued = dequeued > 0 && queueAfterFlush === 0;

            // reset() rejects a pending flush with an AbortError and leaves the decoder unconfigured; close() closes it.
            decoder.decode(chunks[0]);
            const pending = decoder.flush();
            decoder.reset();
            try { await pending; } catch (e) { r.resetFlush = e.name; }
            r.states.push(decoder.state);
            decoder.close();
            r.states.push(decoder.state);
            try { decoder.configure({ codec: 'vp8' }); } catch (e) { r.closedConfigure = e.name; }

            // An unsupported configuration closes the decoder with a NotSupportedError.
            r.unsupported = await new Promise(resolve => {
              const d = new VideoDecoder({ output() {}, error: e => resolve([e.name, d.state]) });
              d.configure({ codec: 'avc1.42001E' });
            });

            // Audio: decoded AudioData keeps the chunk's timestamp; copyTo gives the samples.
            const audio = [];
            const audioDecoder = new AudioDecoder({ output: a => audio.push(a), error: e => r.audioError = e.name });
            audioDecoder.configure({ codec: 'opus', sampleRate: 48000, numberOfChannels: 1 });
            audioDecoder.decode(new EncodedAudioChunk({ type: 'key', timestamp: 20000, data: new Uint8Array([255, 0, 51]) }));
            await audioDecoder.flush();
            const samples = new Float32Array(3);
            audio[0].copyTo(samples, { planeIndex: 0 });
            r.audio = [audio[0].timestamp, audio[0].numberOfFrames, audio[0].sampleRate, Array.from(samples, v => Math.round(v * 100) / 100)];

            // The decoded frame draws on a canvas, and a canvas makes a VideoFrame.
            const canvas = document.getElementById('c'), ctx = canvas.getContext('2d');
            ctx.fillStyle = '#fff';
            ctx.fillRect(0, 0, 80, 60);
            ctx.drawImage(frames[0], 0, 0, 40, 60);
            ctx.drawImage(frames[1], 40, 0, 40, 60);
            r.drawn = [Array.from(ctx.getImageData(10, 10, 1, 1).data), Array.from(ctx.getImageData(60, 10, 1, 1).data)];
            const fromCanvas = new VideoFrame(canvas, { timestamp: 7 });
            const copy = new Uint8Array(fromCanvas.allocationSize());
            await fromCanvas.copyTo(copy);
            r.fromCanvas = [fromCanvas.format, fromCanvas.codedWidth, fromCanvas.codedHeight, fromCanvas.timestamp, Array.from(copy.slice(0, 4))];
            frames[0].close();
            try { ctx.drawImage(frames[0], 0, 0); } catch (e) { r.closedDraw = e.name; }

            // A video's current frame makes a VideoFrame, with the video's position as its timestamp.
            const video = document.getElementById('v');
            if (video.readyState < 2) await new Promise(resolve => video.addEventListener('loadeddata', resolve, { once: true }));
            const fromVideo = new VideoFrame(video);
            const videoCopy = new Uint8Array(fromVideo.allocationSize());
            await fromVideo.copyTo(videoCopy);
            r.fromVideo = [fromVideo.format, fromVideo.codedWidth, fromVideo.codedHeight, fromVideo.timestamp, Array.from(videoCopy.slice(0, 4))];

            // configure() again queues behind the inputs before it: their chunks still come, and a flush before it resolves.
            const again = [];
            const reencoder = new VideoEncoder({ output: c => again.push(c.timestamp), error: e => r.reconfigureError = e.name });
            reencoder.configure({ codec: 'vp8', width: 2, height: 2 });
            reencoder.encode(new VideoFrame(new Uint8Array(pixel(1, 2, 3)), { format: 'RGBA', codedWidth: 2, codedHeight: 2, timestamp: 1 }));
            const before = reencoder.flush();
            reencoder.configure({ codec: 'vp8', width: 2, height: 2 });
            reencoder.encode(new VideoFrame(new Uint8Array(pixel(4, 5, 6)), { format: 'RGBA', codedWidth: 2, codedHeight: 2, timestamp: 2 }));
            await before;
            await reencoder.flush();
            r.reconfigured = again;
            return JSON.stringify(r);
          })().then(v => window.result = v, e => window.result = 'failed: ' + e);
        </script>
        """;

    [Fact]
    public async Task WebCodecs_encode_and_decode_keep_timestamps_flush_and_reset_follow_the_specification_and_frames_draw_on_a_canvas()
    {
        await using var session = await Session.OpenAsync(WebCodecsPage, codecs: new FakeCodecs());

        var result = await session.WaitForAsync("window.result === undefined ? '' : 'done'", "done");
        result = await session.EvaluateAsync("window.result");
        const string Expected = """
            {"supported":[true,false,true,true],"invalid":"TypeError","encodeQueue":2,"chunks":[["key",-1000,33333,4],["delta",32333,null,4]],
            "meta":[true,false],"states":["unconfigured","configured","unconfigured","closed"],"keyRequired":"DataError",
            "frames":[["BGRX",2,2,-1000,33333],["BGRX",2,2,32333,null]],"keyAfterFlush":"DataError","dequeued":true,
            "resetFlush":"AbortError","closedConfigure":"InvalidStateError","unsupported":["NotSupportedError","closed"],
            "audio":[20000,3,48000,[1,0,0.2]],"drawn":[[200,30,40,255],[20,180,60,255]],
            "fromCanvas":["BGRA",80,60,7,[40,30,200,255]],"closedDraw":"InvalidStateError","fromVideo":["BGRX",64,36,0,[0,128,200,255]],"reconfigured":[1,2]}
            """;
        Assert.Equal(Expected.Replace("\n", "", StringComparison.Ordinal),
            JsonSerializer.Deserialize<string>(result));

        // The canvas with the two decoded frames side by side, red and green, scaled up; a new frame after the script.
        await session.EvaluateAsync("document.body.style.background = '#fff'; 0");
        var (pixels, stride) = await session.ScreenshotAsync("webcodecs-frames-on-canvas.png");
        Assert.Equal((byte)40, pixels[100 * stride + 100 * 4]);
        Assert.Equal((byte)200, pixels[100 * stride + 100 * 4 + 2]);
        Assert.Equal((byte)180, pixels[100 * stride + 300 * 4 + 1]);
    }

    [Fact]
    public async Task VideoFrame_copyTo_converts_to_the_format_of_its_options_with_alpha_255_from_an_opaque_format()
    {
        // #1647: BGRX to BGRA kept the X byte (65) as alpha; another format of the options was not converted at all.
        await using var session = await Session.OpenAsync("""
            <script>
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
              })().then(v => window.result = v, e => window.result = 'failed: ' + e);
            </script>
            """, codecs: new FakeCodecs());

        await session.WaitForAsync("window.result === undefined ? '' : 'done'", "done");
        Assert.Equal("128|255|65,65,65,255|0/32|1,2,3,255|3,2,1,4|NotSupportedError|NotSupportedError|TypeError",
            JsonSerializer.Deserialize<string>(await session.EvaluateAsync("window.result")));
    }

    /// <summary>The test media backend with codecs.</summary>
    private sealed class CodecBackend(TestMediaBackend inner, IMediaCodecs codecs) : IMediaBackend
    {
        public MediaSupport CanPlayType(string mimeType) => inner.CanPlayType(mimeType);

        public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames) => inner.CreatePlayer(source, frames);

        public MediaSupport CanPlaySegments(string mimeType) => inner.CanPlaySegments(mimeType);

        public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames) => inner.CreateSegmentPlayer(frames);

        public IMediaCodecs? Codecs => codecs;

        public IAudioOutput? CreateAudioOutput() => inner.CreateAudioOutput();

        public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => inner.DecodeAudio(file, sampleRate);
    }

    /// <summary>The fake codecs: every output synchronously, in the order of the inputs.</summary>
    private sealed class FakeCodecs : IMediaCodecs
    {
        public bool IsSupported(MediaCodecConfig config) =>
            config.Codec == (config.Kind is MediaCodecKind.VideoDecoder or MediaCodecKind.VideoEncoder ? "vp8" : "opus");

        public IMediaDecoder CreateDecoder(MediaCodecConfig config, IMediaDecoderOutput output) => new Codec(config, output, null);

        public IMediaEncoder CreateEncoder(MediaCodecConfig config, IMediaEncoderOutput output) => new Codec(config, null, output);

        private sealed class Codec(MediaCodecConfig config, IMediaDecoderOutput? decoded, IMediaEncoderOutput? encoded) : IMediaDecoder, IMediaEncoder
        {
            private bool _keyNext = true;

            public void Decode(EncodedMediaChunk chunk)
            {
                var bytes = chunk.Data.ToArray();
                if (config.Kind == MediaCodecKind.AudioDecoder)
                {
                    decoded!.Audio(new CodecAudioData(config.SampleRate, config.Channels, bytes.Length, bytes.Select(b => b / 255f).ToArray(), chunk.Timestamp));
                    return;
                }

                var pixels = new byte[16];
                for (var i = 0; i < 16; i++)
                {
                    pixels[i] = bytes[i % 4];
                }

                decoded!.Frame(new CodecVideoFrame(2, 2, 8, pixels, chunk.Timestamp, chunk.Duration));
            }

            public void Encode(CodecVideoFrame frame, bool keyFrame)
            {
                encoded!.Chunk(new EncodedMediaChunk(keyFrame || _keyNext, frame.Timestamp, frame.Duration, frame.Pixels[..4].ToArray()), ReadOnlyMemory<byte>.Empty);
                _keyNext = false;
            }

            public void Encode(CodecAudioData data) =>
                encoded!.Chunk(new EncodedMediaChunk(true, data.Timestamp, null, new byte[data.Frames]), ReadOnlyMemory<byte>.Empty);

            public Task FlushAsync(CancellationToken cancellationToken)
            {
                _keyNext = true;
                decoded?.Flushed();
                encoded?.Flushed();
                return Task.CompletedTask;
            }

            public void Reset() => _keyNext = true;

            public void Dispose()
            {
            }
        }
    }
}
