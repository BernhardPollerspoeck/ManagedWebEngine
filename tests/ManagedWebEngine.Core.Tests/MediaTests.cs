using System.Globalization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using SkiaSharp;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The video and audio elements through the real stack (#1202) with the test media backend: the resource fetched with Range
/// requests from a local server, the events in the standard's order, seeking, the end, autoplay, source selection and the
/// engine-drawn controls.
/// </summary>
public sealed partial class MediaTests
{
    private const int Width = 400;
    private const int Height = 300;
    private static readonly PageId Page = new(1);
    private static readonly byte[] Clip = TestMediaBackend.CreateResource(64, 36, 2, padding: 10_000);

    // Every media event of every media element, in order, as "id:type".
    private const string Logger = """
        <script>
          window.log = [];
          for (const el of document.querySelectorAll('video, audio')) {
            for (const type of ['loadstart', 'progress', 'suspend', 'abort', 'error', 'emptied', 'stalled', 'loadedmetadata',
              'loadeddata', 'canplay', 'canplaythrough', 'playing', 'waiting', 'seeking', 'seeked', 'ended', 'durationchange',
              'timeupdate', 'play', 'pause', 'ratechange', 'resize', 'volumechange']) {
              el.addEventListener(type, () => log.push(el.id + ':' + type));
            }
          }
        </script>
        """;

    [Fact]
    public async Task A_video_loads_with_range_requests_and_fires_the_events_in_order_through_play_seek_and_ended()
    {
        await using var session = await Session.OpenAsync("""
            <video id="v" src="/clip.test" controls width="320" height="180"></video>
            """);

        var loaded = await session.WaitForAsync("log.join()", "v:canplaythrough", contains: true);
        Assert.Equal("v:loadstart,v:durationchange,v:loadedmetadata,v:loadeddata,v:progress,v:canplay,v:canplaythrough", loaded);
        Assert.Equal("""[2,4,2,64,36,"http"]""", await session.EvaluateAsync(
            "[v.duration, v.readyState, v.networkState, v.videoWidth, v.videoHeight, v.currentSrc.slice(0, 4)]"
                .Replace("v.", "document.getElementById('v').", StringComparison.Ordinal)));

        // The backend read the header and the "index" at the end: two Range requests, nothing without a range.
        var ranges = session.Server.Received.Where(r => r.Target == "/clip.test").Select(r => r.Header("Range")).ToList();
        Assert.Equal(["bytes=0-63", $"bytes={Clip.Length - 16}-{Clip.Length - 1}"], ranges);

        await session.EvaluateAsync("log.length = 0; document.getElementById('v').play(); 0");
        Assert.Equal("v:play,v:playing", await session.WaitForAsync("log.join()", "v:playing", contains: true));

        await session.EvaluateAsync("log.length = 0; document.getElementById('v').currentTime = 1; 0");
        Assert.Equal("v:seeking,v:timeupdate,v:seeked", await session.WaitForAsync("log.join()", "v:seeked", contains: true));
        Assert.Equal("[1,false]", await session.EvaluateAsync("[document.getElementById('v').currentTime, document.getElementById('v').seeking]"));

        await session.EvaluateAsync("log.length = 0; 0");
        session.Backend.Players.Single().Advance(5);
        Assert.Equal("v:timeupdate,v:timeupdate,v:pause,v:ended", await session.WaitForAsync("log.join()", "v:ended", contains: true));
        Assert.Equal("[true,true,2]", await session.EvaluateAsync(
            "[document.getElementById('v').ended, document.getElementById('v').paused, document.getElementById('v').currentTime]"));
    }

    [Fact]
    public async Task Autoplay_plays_only_muted_and_source_children_are_chosen_by_canPlayType()
    {
        await using var session = await Session.OpenAsync("""
            <video id="loud" src="/clip.test" autoplay></video>
            <video id="quiet" src="/clip.test" autoplay muted></video>
            <video id="picked"><source src="/clip.webm" type="video/webm"><source src="/clip.test" type="video/x-mwe-test"></video>
            <audio id="none"><source src="/clip.webm" type="video/webm"></audio>
            """);

        await session.WaitForAsync("log.join()", "quiet:playing", contains: true);
        await session.WaitForAsync("log.join()", "picked:canplaythrough", contains: true);
        await session.WaitForAsync("log.join()", "loud:canplaythrough", contains: true);

        Assert.Equal("""[true,false,"/clip.test",4,"","probably","maybe"]""", await session.EvaluateAsync("""
            [document.getElementById('loud').paused, document.getElementById('quiet').paused,
             new URL(document.getElementById('picked').currentSrc).pathname, document.getElementById('none').error.code,
             document.getElementById('none').canPlayType('video/webm'), document.getElementById('none').canPlayType('video/x-mwe-test'),
             document.getElementById('none').canPlayType('video/mp4; codecs="avc1"')]
            """));
        Assert.DoesNotContain(session.Server.Received, r => r.Target == "/clip.webm");
    }

    [Fact]
    public async Task The_controls_play_and_pause_on_a_click_seek_on_the_timeline_and_ask_the_host_for_fullscreen()
    {
        // The video's content box is 320×180 at the top left; its control bar is the bottom 40 px.
        await using var session = await Session.OpenAsync("""
            <video id="v" src="/clip.test" controls style="display:block;width:320px;height:180px"></video>
            """);
        await session.WaitForAsync("log.join()", "v:canplaythrough", contains: true);
        var parts = MediaControlsLayout.Parts(new Primitives.Size(320, 180), video: true).ToDictionary(p => p.Part, p => p.Rect);

        await session.ClickAsync(Center(parts[MediaControlPart.PlayPause]));
        await session.WaitForAsync("document.getElementById('v').paused", "false");
        await session.ClickAsync(Center(parts[MediaControlPart.PlayPause]));
        await session.WaitForAsync("document.getElementById('v').paused", "true");

        var timeline = parts[MediaControlPart.Timeline];
        await session.ClickAsync(new Primitives.Point(timeline.X + timeline.Width * 0.75f, timeline.Y + timeline.Height / 2));
        await session.WaitForAsync("log.join()", "v:seeked", contains: true);
        var time = double.Parse(await session.EvaluateAsync("document.getElementById('v').currentTime"), CultureInfo.InvariantCulture);
        Assert.Equal(1.5, time, 1);

        await session.ClickAsync(Center(parts[MediaControlPart.Mute]));
        await session.WaitForAsync("document.getElementById('v').muted", "true");

        // The button takes the Fullscreen API's way (#1507): the host is asked, and the video fills the page once it agrees.
        var fullscreen = session.NextMessageAsync<FullscreenRequested>();
        await session.ClickAsync(Center(parts[MediaControlPart.Fullscreen]));
        Assert.Equal(new FullscreenRequested(Page, true), await fullscreen);
        await session.SendAsync(new FullscreenAnswered(Page, true));
        await session.WaitForAsync("document.fullscreenElement === document.getElementById('v') && document.getElementById('v').matches(':fullscreen')", "true");

        Assert.Equal(["Play", "Pause", "Seek"], session.Backend.Players.Single().Calls.Select(c => c.Split(' ')[0]).ToList());
    }

    [Fact]
    public async Task A_permissions_policy_without_fullscreen_and_autoplay_stops_the_fullscreen_button_and_the_autoplay()
    {
        // #1425: the page's Permissions-Policy header disables both features in it; play() and the play button still work.
        await using var session = await Session.OpenAsync("""
            <video id="v" src="/clip.test" controls autoplay muted style="display:block;width:320px;height:180px"></video>
            """, headers: [("Permissions-Policy", "fullscreen=(), autoplay=()")]);
        await session.WaitForAsync("log.join()", "v:canplaythrough", contains: true);
        Assert.Equal("[true,false,false]", await session.EvaluateAsync(
            "[document.getElementById('v').paused, document.featurePolicy.allowsFeature('fullscreen'), document.featurePolicy.allowsFeature('autoplay')]"));
        var parts = MediaControlsLayout.Parts(new Primitives.Size(320, 180), video: true).ToDictionary(p => p.Part, p => p.Rect);

        await session.ClickAsync(Center(parts[MediaControlPart.Fullscreen]));
        await session.ClickAsync(Center(parts[MediaControlPart.PlayPause]));
        await session.WaitForAsync("document.getElementById('v').paused", "false");
        Assert.DoesNotContain(session.Seen, m => m is FullscreenRequested);
    }

    [Fact]
    public async Task Play_without_a_supported_source_rejects_and_changes_nothing_by_script_or_by_the_controls()
    {
        await using var session = await Session.OpenAsync("""
            <video id="bad" controls style="display:block;width:320px;height:180px"><source src="/clip.webm" type="video/webm"></video>
            """);
        await session.WaitForAsync("log.join()", "bad:error", contains: true);
        var play = MediaControlsLayout.Parts(new Primitives.Size(320, 180), video: true).Single(p => p.Part == MediaControlPart.PlayPause).Rect;

        Assert.Equal("\"NotSupportedError\"", await session.EvaluateAsync(
            "log.length = 0; document.getElementById('bad').play().then(() => 'resolved', (e) => e.name)"));
        await session.ClickAsync(Center(play));

        Assert.Equal("""[true,4,""]""", await session.EvaluateAsync(
            "[document.getElementById('bad').paused, document.getElementById('bad').error.code, log.join()]"));
        Assert.Empty(session.Backend.Players);
    }

    private static Primitives.Point Center(Primitives.Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    [Fact]
    public async Task A_missing_codec_plugin_shows_the_hint_with_the_installation_page_and_a_click_on_it_opens_the_page()
    {
        const string page = "https://help.ubuntu.com/community/RestrictedFormats";
        await using var session = await Session.OpenAsync("""
            <video id="v" src="/clip.test" controls width="400" height="225" style="background: #111"></video>
            """, new Media.MediaMissingPlugin("H.264 (Main Profile) decoder", page));

        await session.WaitForAsync("log.join()", "v:error", contains: true);
        Assert.Equal("[4,3]", await session.EvaluateAsync("[document.getElementById('v').error.code, document.getElementById('v').networkState]"));

        // A new frame after the error: the notice over the video box, above the controls bar, with light text in a dark panel.
        await session.EvaluateAsync("document.body.style.background = '#fff'; 0");
        var (pixels, stride) = await session.ScreenshotAsync("missing-plugin.png");
        var notice = MediaControlsLayout.Notice(new Primitives.Size(400, 225), video: true, lines: 2);
        var (light, dark) = (0, 0);
        for (var y = (int)notice.Y + 2; y < (int)(notice.Y + notice.Height) - 2; y++)
        {
            for (var x = (int)notice.X + 4; x < (int)(notice.X + notice.Width) - 4; x++)
            {
                var red = pixels[y * stride + x * 4 + 2];
                light += red > 128 ? 1 : 0;
                dark += red < 16 ? 1 : 0;
            }
        }

        Assert.True(light > 50, $"The notice shows no text ({light} light pixels).");
        Assert.True(dark > light, $"The notice has no dark panel ({dark} dark pixels).");

        await session.ClickAsync(new Primitives.Point(200, (float)(notice.Y + notice.Height / 2)));
        var clicked = await session.NextMessageAsync<LinkClicked>();
        Assert.Equal(page, clicked.Url);
    }

    [Fact]
    public async Task Clear_key_answers_the_encrypted_event_with_a_license_request_and_takes_the_license()
    {
        var (init, _) = Mp4DecryptionTests.Clear();
        var (encryptedInit, _) = Contracts.Tests.Media.CencEncryptor.Encrypt(init, [], Convert.FromHexString("2f05477fc24bb4faefd86517156daffc"), new byte[16]);
        var license = System.Text.Encoding.UTF8.GetString(Mp4DecryptionTests.License());
        await using var session = await Session.OpenAsync($$"""
            <video id="v"></video>
            <script>
              window.eme = [];
              const v = document.getElementById('v');
              const text = (buffer) => String.fromCharCode(...new Uint8Array(buffer));
              navigator.requestMediaKeySystemAccess('com.example.none', [{ videoCapabilities: [{ contentType: 'video/x-mwe-test' }] }])
                .catch((e) => eme.push('none:' + e.name));
              navigator.requestMediaKeySystemAccess('org.w3.clearkey', [
                { initDataTypes: ['cenc'], videoCapabilities: [{ contentType: 'video/x-mwe-test' }], persistentState: 'required' },
                { label: 'ok', initDataTypes: ['webm', 'cenc', 'nope'], videoCapabilities: [{ contentType: 'video/x-mwe-test' }, { contentType: 'video/x-unknown' }] },
              ]).then(async (access) => {
                const configuration = access.getConfiguration();
                eme.push(access.keySystem, configuration.label, configuration.initDataTypes.join('+'), configuration.videoCapabilities.length,
                  configuration.sessionTypes.join('+'), configuration.persistentState);
                const keys = await access.createMediaKeys();
                await v.setMediaKeys(keys);
                eme.push('mediaKeys:' + (v.mediaKeys === keys));
                try { keys.createSession('persistent-license'); } catch (e) { eme.push('persistent:' + e.name); }
                v.onencrypted = async (e) => {
                  eme.push('encrypted:' + e.initDataType + ':' + (e instanceof MediaEncryptedEvent) + ':' + e.initData.byteLength);
                  const s = keys.createSession();
                  s.onmessage = async (m) => {
                    eme.push('message:' + m.messageType + ':' + (m instanceof MediaKeyMessageEvent) + ':' + text(m.message).replaceAll('"', "'"));
                    try { await s.update(new TextEncoder().encode('{}')); } catch (err) { eme.push('bad:' + err.name); }
                    await s.update(new TextEncoder().encode('{{license}}'));
                  };
                  s.onkeystatuseschange = () => {
                    const statuses = [];
                    s.keyStatuses.forEach((status, id) => statuses.push(new Uint8Array(id)[0].toString(16) + '=' + status));
                    eme.push('statuses:' + s.keyStatuses.size + ':' + statuses.join());
                  };
                  await s.generateRequest(e.initDataType, e.initData);
                  eme.push('session:' + (s.sessionId !== ''));
                  try { await s.generateRequest(e.initDataType, e.initData); } catch (err) { eme.push('again:' + err.name); }
                };
                const ms = new MediaSource();
                ms.onsourceopen = () => {
                  const sb = ms.addSourceBuffer('video/x-mwe-test');
                  sb.appendBuffer(new Uint8Array([{{string.Join(",", encryptedInit)}}]));
                };
                v.src = URL.createObjectURL(ms);
              });
            </script>
            """);

        Assert.Equal(
            "none:NotSupportedError,org.w3.clearkey,ok,webm+cenc,1,temporary,not-allowed,mediaKeys:true,persistent:NotSupportedError,"
                + "encrypted:cenc:true:52,session:true,again:InvalidStateError,"
                + "message:license-request:true:{'kids':['LwVHf8JLtPrv2GUXFW2v_A'],'type':'temporary'},bad:TypeError,"
                + "statuses:1:2f=usable",
            await session.WaitForAsync("eme.join()", "statuses:", contains: true));
    }

    [Fact]
    public async Task A_MediaSource_feeds_the_video_through_its_SourceBuffer_and_plays_across_both_segments_with_a_seek()
    {
        await using var session = await Session.OpenAsync("""
            <video id="v" width="320" height="180"></video>
            <script>
              const bytes = (text) => Uint8Array.from(text, (c) => c.charCodeAt(0));
              window.mse = [];
              const ms = new MediaSource();
              window.ms = ms;
              for (const type of ['sourceopen', 'sourceended', 'sourceclose']) ms.addEventListener(type, () => mse.push('ms:' + type));
              ms.onsourceopen = () => {
                const sb = ms.addSourceBuffer('video/x-mwe-test');
                window.sb = sb;
                for (const type of ['updatestart', 'update', 'updateend', 'error', 'abort']) sb.addEventListener(type, () => mse.push('sb:' + type));
                const parts = [bytes('MWEINIT 64 36\nMWESEG 0 1\n'), bytes('MWESEG 1 2\n').buffer];
                sb.onupdateend = () => { if (parts.length) sb.appendBuffer(parts.shift()); else if (ms.readyState === 'open') ms.endOfStream(); };
                sb.appendBuffer(parts.shift());
                for (const call of [() => sb.appendBuffer(parts[0]), () => ms.addSourceBuffer('video/webm'), () => URL.createObjectURL({})]) {
                  try { call(); } catch (e) { mse.push('throws:' + e.name); }
                }
              };
              document.getElementById('v').src = URL.createObjectURL(ms);
            </script>
            """);

        Assert.Equal(
            "ms:sourceopen,throws:InvalidStateError,throws:NotSupportedError,throws:TypeError,sb:updatestart,sb:update,sb:updateend,"
                + "sb:updatestart,sb:update,sb:updateend,ms:sourceended",
            await session.WaitForAsync("mse.join()", "ms:sourceended", contains: true));
        await session.WaitForAsync("log.join()", "v:canplay", contains: true);
        Assert.Equal("""["ended",2,1,0,2,2,3,"blob:",true,false,1,true,false]""", await session.EvaluateAsync("""
            [ms.readyState, ms.duration, sb.buffered.length, sb.buffered.start(0), sb.buffered.end(0), v.duration, v.readyState,
             v.currentSrc.slice(0, 5), MediaSource.isTypeSupported('video/x-mwe-test'), MediaSource.isTypeSupported('video/webm'),
             ms.sourceBuffers.length, ms.sourceBuffers[0] === sb, sb.updating]
            """.Replace("v.", "document.getElementById('v').", StringComparison.Ordinal)));
        var player = Assert.Single(session.Backend.SegmentPlayers);
        Assert.Contains("EndOfStream", player.Calls);

        // A seek into the second segment, then playing on to the end of the stream.
        await session.EvaluateAsync("log.length = 0; document.getElementById('v').currentTime = 1.5; 0");
        Assert.Equal("v:seeking,v:timeupdate,v:seeked", await session.WaitForAsync("log.join()", "v:seeked", contains: true));

        // The frame of the new position in the video's box.
        await session.EvaluateAsync("document.body.style.background = '#fff'; 0");
        var (pixels, stride) = await session.ScreenshotAsync("media-source.png");
        var (b, g, r) = TestMediaBackend.ColorAt(1.5);
        var centre = 90 * stride + 160 * 4;
        Assert.Equal([b, g, r], pixels[centre..(centre + 3)]);

        await session.EvaluateAsync("log.length = 0; document.getElementById('v').play(); 0");
        await session.WaitForAsync("log.join()", "v:playing", contains: true);
        player.Advance(1);
        await session.WaitForAsync("log.join()", "v:ended", contains: true);
        Assert.Equal("[true,2]", await session.EvaluateAsync("[document.getElementById('v').ended, document.getElementById('v').currentTime]"));

        // Loading something else closes the source.
        await session.EvaluateAsync("document.getElementById('v').removeAttribute('src'); document.getElementById('v').load(); 0");
        Assert.Equal("closed", await session.WaitForAsync("ms.readyState", "closed"));
        await session.WaitForAsync("mse.join()", "ms:sourceclose", contains: true);

        // A MediaSource attached by setting src after the document's load opens, as players attach it; abort() resets the
        // parser, so a segment appended in part is dropped and the next append starts over.
        Assert.Equal("""["open",1]""", await session.EvaluateAsync("""
            new Promise((resolve) => {
              const later = new MediaSource();
              later.addEventListener('sourceopen', () => {
                const sb = later.addSourceBuffer('video/x-mwe-test');
                sb.appendBuffer(Uint8Array.from('MWEINIT 64 36\nMWESEG 0 ', (c) => c.charCodeAt(0)));
                sb.addEventListener('updateend', () => {
                  sb.abort();
                  sb.addEventListener('updateend', () => resolve([later.readyState, sb.buffered.length]), { once: true });
                  sb.appendBuffer(Uint8Array.from('MWESEG 0 1\n', (c) => c.charCodeAt(0)));
                }, { once: true });
              });
              document.getElementById('v').src = URL.createObjectURL(later);
            })
            """));
        Assert.Equal(2, session.Backend.SegmentPlayers.Count);
    }

    [GeneratedRegex(@"^bytes=(\d+)-(\d+)$")]
    private static partial Regex RangePattern();

    // The page, and the clip with Range support (206 with Content-Range); a request without Range gets the whole clip.
    private static byte[] Serve(ReceivedRequest request, string body, (string Name, string Value)[]? headers = null)
    {
        if (request.Target == "/")
        {
            return LocalHttpServer.Response("HTTP/1.1 200 OK", body, [("Content-Type", "text/html"), .. headers ?? []]);
        }

        if (request.Target != "/clip.test")
        {
            return LocalHttpServer.Response("HTTP/1.1 404 Not Found", "");
        }

        if (request.Header("Range") is { } range && RangePattern().Match(range) is { Success: true } match)
        {
            var start = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var end = Math.Min(Clip.Length - 1, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
            return LocalHttpServer.Response("HTTP/1.1 206 Partial Content", Clip[start..(end + 1)],
                ("Content-Type", TestMediaBackend.VideoType), ("Content-Range", $"bytes {start}-{end}/{Clip.Length}"));
        }

        return LocalHttpServer.Response("HTTP/1.1 200 OK", Clip, ("Content-Type", TestMediaBackend.VideoType));
    }

    [Fact]
    public async Task DecodeAudioData_hands_a_file_its_own_decoder_does_not_know_to_the_media_backend()
    {
        await using var session = await Session.OpenAsync("<p>web audio</p>");
        (int Length, int Rate)? asked = null;
        session.Backend.Decoder = (file, rate) =>
        {
            asked = (file.Length, rate);
            // "ID3" opens an MP3; anything else is no format of this backend.
            return file[0] == 0x49 ? new Media.DecodedAudio(rate, 2, [.. Enumerable.Range(0, 200).Select(i => i / 1000f)]) : null;
        };

        await session.EvaluateAsync("""
            window.decoded = 'pending';
            new OfflineAudioContext(1, 128, 22050).decodeAudioData(new Uint8Array([0x49, 0x44, 0x33, 4, 0, 0]).buffer).then(
              b => decoded = [b.numberOfChannels, b.length, b.sampleRate, Math.round(b.getChannelData(1)[3] * 1000)].join(),
              e => decoded = e.name);
            0
            """);
        Assert.Equal("2,100,22050,7", await session.WaitForAsync("String(decoded)", "2,", contains: true));
        Assert.Equal((6, 22050), asked);

        await session.EvaluateAsync("""
            decoded = 'pending';
            new OfflineAudioContext(1, 128, 22050).decodeAudioData(new Uint8Array([1, 2, 3]).buffer).then(
              () => decoded = 'decoded', e => decoded = e.name);
            0
            """);
        Assert.Equal("EncodingError", await session.WaitForAsync("String(decoded)", "EncodingError"));
    }

    [Fact]
    public async Task An_audio_context_reads_latencyHint_as_a_category_or_a_double()
    {
        // WebIDL's union (#1573): a number is the double; anything else, also null and a boolean, becomes the category's string.
        await using var session = await Session.OpenAsync("<p>web audio</p>");
        Assert.Equal("\"TypeError,TypeError,TypeError,ok,ok\"", await session.EvaluateAsync("""
            [null, true, Infinity, 0.02, 'playback'].map((latencyHint) => {
              try { new AudioContext({ latencyHint }).close(); return 'ok'; } catch (e) { return e.name; }
            }).join()
            """));
    }

    [Fact]
    public async Task An_audio_context_waits_for_activation_then_renders_into_the_audio_output_with_its_events()
    {
        await using var session = await Session.OpenAsync("<p style='height:200px'>web audio</p>");
        await session.EvaluateAsync("""
            window.events = [];
            window.ctx = new AudioContext();
            ctx.onstatechange = () => events.push('state:' + ctx.state);
            events.push('created:' + ctx.state);
            ctx.resume().then(() => events.push('resumed:' + ctx.state));
            const osc = new OscillatorNode(ctx, { frequency: 1000 });
            osc.connect(ctx.destination);
            osc.onended = () => events.push('ended');
            osc.start();
            osc.stop(0.02);
            0
            """);

        // Without the person's activation it stays suspended and resume() waits: nothing reaches the output.
        Assert.Equal("created:suspended", await session.WaitForAsync("events.join()", "created:suspended"));
        Assert.Empty(session.Backend.AudioOutputs);

        await session.ClickAsync(new Primitives.Point(50, 50));
        Assert.Equal("true", await session.WaitForAsync("String(events.includes('ended'))", "true"));
        var events = await session.WaitForAsync("events.join()", "ended", contains: true);
        Assert.StartsWith("created:suspended,", events, StringComparison.Ordinal);
        Assert.Contains("state:running", events, StringComparison.Ordinal);
        Assert.Contains("resumed:running", events, StringComparison.Ordinal);

        // The tone went to the backend's output at the context's format; the clock thread did not take over.
        var output = session.Backend.AudioOutputs.Single();
        Assert.Equal(new Media.AudioOutputFormat(48000, 2), output.Format);
        Assert.True(output.ReceivedFrames >= 960, $"{output.ReceivedFrames} frames reached the output.");
        Assert.True(output.Received.Take(960 * 2).Max() > 0.9f, "The output got no tone.");

        await session.EvaluateAsync("events.length = 0; ctx.suspend().then(() => events.push('suspended:' + ctx.state)); 0");
        Assert.Contains("suspended:suspended", await session.WaitForAsync("events.join()", "suspended:", contains: true), StringComparison.Ordinal);
        await session.EvaluateAsync("events.length = 0; ctx.close().then(() => events.push('closed:' + ctx.state)); 0");
        Assert.Contains("closed:closed", await session.WaitForAsync("events.join()", "closed:", contains: true), StringComparison.Ordinal);
        Assert.True(SpinWait.SpinUntil(() => output.IsDisposed, TimeSpan.FromSeconds(30)), "The closed context kept its output.");
    }

    [Fact]
    public async Task An_audio_context_of_a_document_without_autoplay_stays_suspended_after_a_click_and_close_rejects_its_resume()
    {
        await using var session = await Session.OpenAsync("<p style='height:200px'>web audio</p>",
            headers: [("Permissions-Policy", "autoplay=()")]);
        await session.EvaluateAsync("""
            window.events = [];
            window.ctx = new AudioContext();
            ctx.resume().then(() => events.push('resumed'), e => events.push('rejected:' + e.name));
            document.addEventListener('click', () => events.push('click'));
            0
            """);
        await session.ClickAsync(new Primitives.Point(50, 50));

        // The click is the document's activation, but the policy blocks autoplay: still suspended, resume() still waits.
        Assert.Equal("click", await session.WaitForAsync("events.join()", "click"));
        Assert.Equal("""["suspended","click"]""", await session.EvaluateAsync("[ctx.state, events.join()]"));
        Assert.Empty(session.Backend.AudioOutputs);

        await session.EvaluateAsync("ctx.close(); 0");
        Assert.Equal("click,rejected:InvalidStateError", await session.WaitForAsync("events.join()", "rejected:", contains: true));
        Assert.Equal("\"closed\"", await session.EvaluateAsync("ctx.state"));
    }

    internal sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private readonly CancellationTokenSource _timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private readonly List<EngineMessage> _seen = [];
        private long _requestId;
        private long _time = 10_000;

        private Session(IEngineConnection connection, LocalHttpServer server, TestMediaBackend backend)
        {
            _connection = connection;
            Server = server;
            Backend = backend;
            _timeout.CancelAfter(TimeSpan.FromSeconds(30));
            _messages = connection.ReadMessagesAsync(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        }

        public LocalHttpServer Server { get; }

        public TestMediaBackend Backend { get; }

        public IFrameBuffers Frames => _connection.Frames;

        /// <summary>The messages read while waiting for others and not taken yet.</summary>
        public IReadOnlyList<EngineMessage> Seen => _seen;

        public static async Task<Session> OpenAsync(string body, Media.MediaMissingPlugin? missingPlugin = null,
            (string Name, string Value)[]? headers = null, Media.ICaptureBackend? capture = null, Media.IMediaCodecs? codecs = null,
            (string Path, string Script)[]? scripts = null, Script.ScriptLimits? limits = null, Script.IScriptEngine? script = null)
        {
            var html = "<!DOCTYPE html><style>body{margin:0}</style>" + body + Logger;
            var server = LocalHttpServer.Respond(request => scripts?.FirstOrDefault(s => s.Path == request.Target) is { Script: { } served }
                ? LocalHttpServer.Response("HTTP/1.1 200 OK", served, ("Content-Type", "text/javascript"))
                : Serve(request, html, headers));
            var backend = new TestMediaBackend { MissingPlugin = missingPlugin };
            var services = Services(backend, codecs) with { Capture = capture, Script = script ?? new JintScriptEngine() };
            var session = new Session(InProcessEngine.Start(limits is null ? services : services with { ScriptLimits = limits }), server, backend);
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/")));
            await session.NextMessageAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
            return session;
        }

        /// <summary>
        /// The next frame, written as PNG to <c>screenshots/media/&lt;name&gt;</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output
        /// folder; not written without a name) and returned as BGRA pixels before it is acknowledged.
        /// </summary>
        public async Task<(byte[] Pixels, int Stride)> ScreenshotAsync(string? name)
        {
            while (await _messages.MoveNextAsync())
            {
                if (_messages.Current is not FrameReady frame)
                {
                    continue;
                }

                var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                await SendAsync(new FrameAck(Page, frame.FrameId));
                if (name is null)
                {
                    return (pixels, frame.Buffer.Stride);
                }

                var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
                    ? folder
                    : Path.Combine(AppContext.BaseDirectory, "screenshots");
                var target = Path.Combine(root, "media");
                Directory.CreateDirectory(target);
                var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var image = SKImage.FromPixelCopy(info, pixels, frame.Buffer.Stride);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(Path.Combine(target, name), png.ToArray(), TestContext.Current.CancellationToken);
                return (pixels, frame.Buffer.Stride);
            }

            throw new InvalidOperationException("The engine ended before a frame.");
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>A second page of the engine on the session's server (#1511: the sound of other pages goes on).</summary>
        public async Task OpenPageAsync(PageId page)
        {
            await SendAsync(new CreatePage(page, Width, Height, 1));
            await SendAsync(new Navigate(page, new NavigationId(page.Value), Server.Url("/")));
            await NextMessageAsync<LoadStateChanged>(m => m.Page == page && m.State == LoadState.Complete);
        }

        public async Task<string> EvaluateAsync(string expression, PageId? page = null)
        {
            var id = ++_requestId;
            await SendAsync(new EvaluateScript(page ?? Page, id, expression, true, true, null));
            var answer = await NextMessageAsync<ScriptEvaluated>(m => m.RequestId == id);
            Assert.Null(answer.Exception);
            return answer.Result?.Json ?? string.Empty;
        }

        /// <summary>Evaluates the expression until its JSON (a string without its quotes) equals, or contains, the expected text.</summary>
        public async Task<string> WaitForAsync(string expression, string expected, bool contains = false)
        {
            while (true)
            {
                var json = await EvaluateAsync(expression);
                var value = json.Length >= 2 && json[0] == '"' ? json[1..^1] : json;
                if (contains ? value.Contains(expected, StringComparison.Ordinal) : value == expected)
                {
                    return value;
                }

                await Task.Delay(10, _timeout.Token);
            }
        }

        public async Task ClickAsync(Primitives.Point point, PageId? page = null)
        {
            _time += 1000;
            await SendAsync(new PointerInput(page ?? Page, PointerAction.Down, point.X, point.Y, MouseButton.Left, MouseButtons.Left, Modifiers.None, _time));
            await SendAsync(new PointerInput(page ?? Page, PointerAction.Up, point.X, point.Y, MouseButton.Left, MouseButtons.None, Modifiers.None, _time + 50));
        }

        /// <summary>The next message of the type that matches (also one that arrived while waiting for another); frames are acknowledged.</summary>
        public async Task<T> NextMessageAsync<T>(Func<T, bool>? matches = null) where T : EngineMessage
        {
            var seen = _seen.OfType<T>().FirstOrDefault(m => matches?.Invoke(m) ?? true);
            if (seen is not null)
            {
                _seen.Remove(seen);
                return seen;
            }

            while (await _messages.MoveNextAsync())
            {
                var message = _messages.Current;
                if (message is FrameReady frame)
                {
                    await SendAsync(new FrameAck(frame.Page, frame.FrameId));
                }

                if (message is T typed && (matches?.Invoke(typed) ?? true))
                {
                    return typed;
                }

                if (message is FullscreenRequested or PermissionRequested or MediaCaptureStateChanged or PictureInPictureChanged or PictureInPictureFrame
                    or DisplayCaptureRequested or DisplayCaptureEnded)
                {
                    _seen.Add(message);
                }
            }

            throw new InvalidOperationException("The engine ended before the message.");
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
            await Server.DisposeAsync();
            _timeout.Dispose();
        }
    }

    private static EngineServices Services(TestMediaBackend backend, Media.IMediaCodecs? codecs = null)
    {
        var paint = new SkiaPaintBackend();
        return Fakes.Services() with
        {
            Http = new Net.HttpClient.HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            BidiResolver = new UnicodeBidiResolver(),
            Layout = services => new LayoutEngine(services),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = paint,
            Compositor = new LayerCompositor(paint),
            Script = new JintScriptEngine(),
            Media = codecs is null ? backend : new CodecBackend(backend, codecs),
            // WebCodecs (#1512): the decoded frames are drawn on a 2D canvas.
            Canvas = new SkiaCanvas2DBackend(),
            WebAudio = new ManagedWebEngine.WebAudio.ManagedWebAudioEngine(),
            KeySystems = [new ManagedWebEngine.Drm.ClearKey.ClearKeySystem()],
        };
    }
}
