using System.Text;
using System.Text.Json;
using ManagedWebEngine.Host;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// getUserMedia through the real stack (#1506) with the test capture backend: the preview of the chosen camera in a video
/// through srcObject, constraints and OverconstrainedError (before any question), the device choice of the prompt, the switch
/// to another camera with applyConstraints, clone, stop freeing the device, the host's StopMediaCapture ending the rest with
/// ended, the capture state messages, devicechange, and the refusal of a Permissions Policy and of an insecure context;
/// getDisplayMedia (#1515) with the test screen: the user gesture, the host's choice every time, the frames in a video, the
/// settings, and the end by the host, by stop() and by the source.
/// </summary>
public sealed class MediaCaptureTests
{
    private static readonly PageId Page = new(1);

    // The own engine (#1578) runs the JavaScript Jint runs, so both give the same answers.
    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Preview_constraints_device_switch_and_stop(string engine)
    {
        var capture = new TestCaptureBackend();
        await using var session = await MediaTests.Session.OpenAsync(
            "<video id='v' muted style='display:block;width:320px;height:240px'></video>"
            + "<script>window.v = document.getElementById('v'); window.out = []; navigator.mediaDevices.ondevicechange = () => out.push('devicechange');</script>", capture: capture,
            script: engine == "il" ? new ManagedWebEngine.Script.IL.ILScriptEngine() : null);

        // Before a device was given: one entry per kind, without ids and names.
        await session.EvaluateAsync("navigator.mediaDevices.enumerateDevices().then(d => window.before = d.map(x => x.kind + '|' + x.label + '|' + x.deviceId).join(','))");
        Assert.Equal("audioinput||,videoinput||", await session.WaitForAsync("window.before ?? ''", "audioinput||,videoinput||"));

        // A required constraint no camera meets: OverconstrainedError, without asking, and without the constraint's name before a
        // grant (it would tell the devices' capabilities).
        await session.EvaluateAsync("navigator.mediaDevices.getUserMedia({video:{width:{exact:5000}}}).catch(e => window.over = e.name + '|' + e.constraint + '|' + (e instanceof DOMException))");
        Assert.Equal("OverconstrainedError||true", await session.WaitForAsync("window.over ?? ''", "OverconstrainedError||true"));
        Assert.Empty(session.Seen.OfType<PermissionRequested>());

        // The prompt offers the fitting devices, the engine's pick first; the person chooses the second camera.
        await session.EvaluateAsync("void navigator.mediaDevices.getUserMedia({audio:true, video:{width:{ideal:320},height:{ideal:240}}}).then(s => {"
            + " window.stream = s; window.got = s.getTracks().map(t => t.kind + '|' + t.label + '|' + t.readyState).join(','); }, e => window.got = e.name)");
        var asked = await session.NextMessageAsync<PermissionRequested>();
        Assert.Equal([PermissionKind.Microphone, PermissionKind.Camera], asked.Kinds);
        Assert.Equal([TestCaptureBackend.Microphone, TestCaptureBackend.FirstCamera, TestCaptureBackend.SecondCamera], asked.Devices!.Select(d => d.Id));
        await session.SendAsync(new PermissionAnswered(Page, asked.RequestId, true, [PermissionState.Prompt, PermissionState.Prompt],
            [asked.Devices!.Single(d => d.Id == TestCaptureBackend.SecondCamera)]));
        Assert.Equal("audio|Test microphone|live,video|Test camera 2|live",
            await session.WaitForAsync("window.got ?? ''", "audio|Test microphone|live,video|Test camera 2|live"));
        await session.EvaluateAsync("v.srcObject = stream; v.play(); stream.getAudioTracks()[0].onended = () => out.push('audio ended')");
        // The state follows each track: the microphone's first, then the camera's.
        var microphoneOn = await session.NextMessageAsync<MediaCaptureStateChanged>();
        Assert.Equal((false, true), (microphoneOn.Camera, microphoneOn.Microphone));
        var on = await session.NextMessageAsync<MediaCaptureStateChanged>();
        Assert.Equal((true, true), (on.Camera, on.Microphone));
        Assert.StartsWith("http://127.0.0.1:", on.Origin, StringComparison.Ordinal);
        Assert.Equal([TestCaptureBackend.Microphone, TestCaptureBackend.SecondCamera], capture.Open.Select(o => o.DeviceId));
        Assert.Equal("\"320,240,30,crop-and-scale,false\"", await session.EvaluateAsync(
            "[...(s => [s.width, s.height, s.frameRate, s.resizeMode])(stream.getVideoTracks()[0].getSettings()), stream.getAudioTracks()[0].getSettings().echoCancellation].join(',')"));
        Assert.Equal("""{"width":{"ideal":320},"height":{"ideal":240}}""", JsonSerializer.Deserialize<string>(await session.EvaluateAsync("JSON.stringify(stream.getVideoTracks()[0].getConstraints())")));

        // The preview: the second camera's (blue) frames in the video, which plays.
        Assert.Equal("4|320|240|false", await session.WaitForAsync("v.readyState + '|' + v.videoWidth + '|' + v.videoHeight + '|' + v.paused", "4|320|240|false"));
        Assert.Equal("true", await session.EvaluateAsync("v.srcObject === stream"));
        // The camera presents another frame, so a frame follows that shows it (the helper pushes frames until one does). Only
        // the Jint case writes the screenshot, so the two cases never write the same file.
        await ScreenshotShowingAsync(session, capture, engine == "jint" ? "capture-preview.png" : null, 160, 120, TestCaptureBackend.ColorOf(TestCaptureBackend.SecondCamera));

        // After the permission the devices have their names and ids; the track moves to the first camera with applyConstraints.
        await session.EvaluateAsync("(async () => { const list = await navigator.mediaDevices.enumerateDevices(); const cam = list.find(d => d.label === 'Test camera 1').deviceId;"
            + " const t = stream.getVideoTracks()[0]; await t.applyConstraints({ deviceId: { exact: cam }, width: 640, height: 480 });"
            + " window.switched = (t.getSettings().deviceId === cam) + '|' + t.getSettings().width + '|' + list.map(d => d.label).join(';'); })()");
        Assert.Equal("true|640|Test microphone;Test camera 1;Test camera 2",
            await session.WaitForAsync("window.switched ?? ''", "true|640|Test microphone;Test camera 1;Test camera 2"));
        Assert.Equal([TestCaptureBackend.Microphone, TestCaptureBackend.FirstCamera], capture.Open.Select(o => o.DeviceId));
        // The element keeps playing the moved track: no new load, no pause (a page without autoplay would freeze otherwise).
        Assert.Equal("640|false", await session.WaitForAsync("v.videoWidth + '|' + v.paused", "640|false"));
        await session.EvaluateAsync("stream.getVideoTracks()[0].applyConstraints({ width: { min: 9999 } }).catch(e => window.over2 = e.name + '|' + e.constraint)");
        Assert.Equal("OverconstrainedError|width", await session.WaitForAsync("window.over2 ?? ''", "OverconstrainedError|width"));

        // A clone shares the device; stopping it leaves the original running, stopping that frees the camera.
        Assert.Equal("\"live|ended|live\"", await session.EvaluateAsync(
            "(() => { const t = stream.getVideoTracks()[0], c = t.clone(); c.stop(); return t.readyState + '|' + c.readyState + '|' + (c.id !== t.id ? 'live' : 'same'); })()"));
        Assert.Contains(capture.Open, o => o.DeviceId == TestCaptureBackend.FirstCamera);
        await session.EvaluateAsync("stream.getVideoTracks()[0].stop()");
        Assert.Equal([TestCaptureBackend.Microphone], capture.Open.Select(o => o.DeviceId));
        var cameraOff = await session.NextMessageAsync<MediaCaptureStateChanged>();
        Assert.Equal((false, true), (cameraOff.Camera, cameraOff.Microphone));
        Assert.Equal("640", await session.EvaluateAsync("stream.getVideoTracks()[0].getSettings().width"));

        // The host ends the rest: the microphone's track fires ended, the device is freed, nothing runs any more.
        await session.SendAsync(new StopMediaCapture(Page));
        Assert.Equal("audio ended", await session.WaitForAsync("out.join(',')", "audio ended"));
        Assert.Empty(capture.Open);
        Assert.Equal(new MediaCaptureStateChanged(Page, string.Empty, false, false), await session.NextMessageAsync<MediaCaptureStateChanged>());
        Assert.Equal("\"ended|false\"", await session.EvaluateAsync("stream.getAudioTracks()[0].readyState + '|' + stream.active"));

        // A device plugged in or out: devicechange.
        capture.RaiseDevicesChanged();
        Assert.Equal("audio ended,devicechange", await session.WaitForAsync("out.join(',')", "audio ended,devicechange"));
    }

    [Fact]
    public async Task Screen_sharing_asks_every_time_shows_the_frames_and_ends_by_the_host_stop_and_the_source()
    {
        var capture = new TestCaptureBackend();
        await using var session = await MediaTests.Session.OpenAsync(
            "<video id='v' muted autoplay style='display:block;width:320px;height:180px'></video>"
            + "<script>window.v = document.getElementById('v'); window.out = [];"
            + " window.share = (options) => { window.got = undefined; navigator.mediaDevices.getDisplayMedia(options).then(s => {"
            + "   window.stream = s; const t = s.getVideoTracks()[0]; t.onended = () => out.push('ended'); const g = t.getSettings();"
            + "   window.got = [s.getTracks().length, t.kind, t.label, g.displaySurface, g.cursor, g.width, g.height].join('|'); }, e => window.got = e.name); };</script>",
            capture: capture);
        var origin = new Primitives.Point(200, 250);

        // Without a user gesture: InvalidStateError, and the host is not asked.
        await session.EvaluateAsync("share()");
        Assert.Equal("InvalidStateError", await session.WaitForAsync("window.got ?? ''", "InvalidStateError"));
        Assert.Empty(session.Seen.OfType<DisplayCaptureRequested>());

        // The person cancels the host's choice: NotAllowedError.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share()");
        var cancelled = await session.NextMessageAsync<DisplayCaptureRequested>();
        Assert.Equal("always", cancelled.Cursor);
        await session.SendAsync(new DisplayCaptureAnswered(Page, cancelled.RequestId, null));
        Assert.Equal("NotAllowedError", await session.WaitForAsync("window.got ?? ''", "NotAllowedError"));

        // Asked again (nothing is stored); the test screen of 1280 × 720 within the page's 320 × 320 at 15 fps, no cursor.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share({ video: { cursor: 'never', width: { max: 320 }, height: 320, frameRate: { ideal: 15 } } })");
        var asked = await session.NextMessageAsync<DisplayCaptureRequested>();
        Assert.Equal("never", asked.Cursor);
        Assert.StartsWith("http://127.0.0.1:", asked.Origin, StringComparison.Ordinal);
        await session.SendAsync(new DisplayCaptureAnswered(Page, asked.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Monitor, "Bildschirm 1", Width: 1280, Height: 720)));
        Assert.Equal("1|video|Bildschirm 1|monitor|never|320|180", await session.WaitForAsync("window.got ?? ''", "1|video|Bildschirm 1|monitor|never|320|180"));
        Assert.Equal(new Media.ScreenCaptureSettings(320, 320, 15, ShowCursor: false), capture.OpenScreenSettings);
        var on = await session.NextMessageAsync<MediaCaptureStateChanged>(m => m.Screen);
        Assert.Equal((false, false), (on.Camera, on.Microphone));

        // The frames in the video.
        await session.EvaluateAsync("v.srcObject = stream");
        Assert.Equal("4|320|180", await session.WaitForAsync("v.readyState + '|' + v.videoWidth + '|' + v.videoHeight", "4|320|180"));
        await ScreenshotShowingAsync(session, capture, "screen-share.png", 160, 90, TestCaptureBackend.ScreenColor);

        // The host's "Beenden": ended, the screen is freed, the state goes off.
        await session.SendAsync(new StopMediaCapture(Page, ScreenOnly: true));
        Assert.Equal("ended", await session.WaitForAsync("out.join(',')", "ended"));
        Assert.Null(capture.OpenScreenSettings);
        Assert.False((await session.NextMessageAsync<MediaCaptureStateChanged>()).Screen);
        // The host lets go of that choice (its portal session) now; the cancelled one had none.
        Assert.Equal(new DisplayCaptureEnded(Page, asked.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // A window, ended by stop(): no event, the screen is freed, the state goes off.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share({ video: true })");
        var window = await session.NextMessageAsync<DisplayCaptureRequested>();
        await session.SendAsync(new DisplayCaptureAnswered(Page, window.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Window, "Editor", Width: 640, Height: 480)));
        Assert.Equal("1|video|Editor|window|always|640|480", await session.WaitForAsync("window.got ?? ''", "1|video|Editor|window|always|640|480"));
        Assert.True((await session.NextMessageAsync<MediaCaptureStateChanged>()).Screen);
        await session.EvaluateAsync("stream.getVideoTracks()[0].stop()");
        Assert.Null(capture.OpenScreenSettings);
        Assert.False((await session.NextMessageAsync<MediaCaptureStateChanged>()).Screen);
        Assert.Equal(new DisplayCaptureEnded(Page, window.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());
        Assert.Equal("\"ended|ended\"", await session.EvaluateAsync("out.join(',') + '|' + stream.getVideoTracks()[0].readyState"));

        // The shared window closes: ended.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share()");
        var closing = await session.NextMessageAsync<DisplayCaptureRequested>();
        await session.SendAsync(new DisplayCaptureAnswered(Page, closing.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Window, "Editor", Width: 640, Height: 480)));
        await session.WaitForAsync("window.got ?? ''", "1|video|Editor|window|always|640|480");
        capture.EndScreens();
        Assert.Equal("ended,ended", await session.WaitForAsync("out.join(',')", "ended,ended"));
        Assert.False((await session.NextMessageAsync<MediaCaptureStateChanged>(m => !m.Screen)).Screen);
        Assert.Equal(new DisplayCaptureEnded(Page, closing.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // An X11 monitor reaches the capture backend as its area of the screen, not as the whole screen; this backend cannot
        // open it (NotReadableError), and the host hears that the choice ended.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share()");
        var monitor = await session.NextMessageAsync<DisplayCaptureRequested>();
        await session.SendAsync(new DisplayCaptureAnswered(Page, monitor.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.X11, DisplaySurface.Monitor, "HDMI-1", Width: 1280, Height: 1024, X: 1920, Y: 0)));
        Assert.Equal("NotReadableError", await session.WaitForAsync("window.got ?? ''", "NotReadableError"));
        Assert.Equal(new Media.X11ScreenSource(null, 0) { X = 1920, Y = 0, Width = 1280, Height = 1024 }, capture.LastScreen);
        Assert.Equal(new DisplayCaptureEnded(Page, monitor.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());
    }

    // The system's sound of a screen share (#1516), with the test source (the capture backend's test tone in place of what the
    // system plays): an audio track only where the person allowed it, ended with the share.
    [Fact]
    public async Task Screen_sharing_with_the_system_sound_has_an_audio_track_only_when_allowed_and_it_ends_with_the_share()
    {
        var capture = new TestCaptureBackend();
        await using var session = await MediaTests.Session.OpenAsync(
            "<script>window.out = [];"
            + " window.share = (options) => { window.got = undefined; navigator.mediaDevices.getDisplayMedia(options).then(s => {"
            + "   window.stream = s; s.getTracks().forEach(t => t.onended = () => out.push(t.kind + ' ended'));"
            + "   const a = s.getAudioTracks()[0]; const g = a ? a.getSettings() : null;"
            + "   window.got = [s.getVideoTracks().length, s.getAudioTracks().length, a ? a.label : '', g ? [g.sampleRate, g.channelCount,"
            + "     g.echoCancellation, g.suppressLocalAudioPlayback].join('/') : ''].join('|'); }, e => window.got = e.name); };</script>",
            capture: capture);
        var origin = new Primitives.Point(200, 250);
        var screen = new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Monitor, "Bildschirm 1", Width: 640, Height: 480);

        // Asked for sound, but the person did not allow the system's: the screen without an audio track.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share({ video: true, audio: true })");
        var silent = await session.NextMessageAsync<DisplayCaptureRequested>();
        Assert.True(silent.Audio);
        await session.SendAsync(new DisplayCaptureAnswered(Page, silent.RequestId, screen));
        Assert.Equal("1|0||", await session.WaitForAsync("window.got ?? ''", "1|0||"));
        Assert.False(capture.SystemAudioOpen);
        var silentState = await session.NextMessageAsync<MediaCaptureStateChanged>(m => m.Screen);
        Assert.False(silentState.ScreenAudio);
        await session.SendAsync(new StopMediaCapture(Page, ScreenOnly: true));
        Assert.Equal(new DisplayCaptureEnded(Page, silent.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // Allowed: an audio track of the system's sound beside the screen's, as Chrome describes it; no microphone.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("out = []; share({ video: true, audio: { suppressLocalAudioPlayback: true } })");
        var allowed = await session.NextMessageAsync<DisplayCaptureRequested>();
        Assert.True(allowed.Audio);
        await session.SendAsync(new DisplayCaptureAnswered(Page, allowed.RequestId, screen with { SystemAudio = true }));
        Assert.Equal("1|1|System Audio|48000/2/false/false", await session.WaitForAsync("window.got ?? ''", "1|1|System Audio|48000/2/false/false"));
        Assert.True(capture.SystemAudioOpen);
        var state = await session.NextMessageAsync<MediaCaptureStateChanged>(m => m.ScreenAudio);
        Assert.Equal((true, false, false), (state.Screen, state.Camera, state.Microphone));

        // The page stops only the screen: the share runs on with its sound until that stops too, then the host hears its end.
        await session.EvaluateAsync("stream.getVideoTracks()[0].stop()");
        Assert.True(capture.SystemAudioOpen);
        await session.EvaluateAsync("stream.getAudioTracks()[0].stop()");
        Assert.False(capture.SystemAudioOpen);
        Assert.Equal(new DisplayCaptureEnded(Page, allowed.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // The shared source goes away (the window closed): the sound ends with it, both tracks fire ended.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("out = []; share({ video: true, audio: true })");
        var closing = await session.NextMessageAsync<DisplayCaptureRequested>();
        await session.SendAsync(new DisplayCaptureAnswered(Page, closing.RequestId, screen with { SystemAudio = true }));
        await session.WaitForAsync("window.got ?? ''", "1|1|System Audio|48000/2/false/false");
        capture.EndScreens();
        Assert.Equal("audio ended,video ended", await session.WaitForAsync("out.slice().sort().join(',')", "audio ended,video ended"));
        Assert.False(capture.SystemAudioOpen);
        Assert.Equal(new DisplayCaptureEnded(Page, closing.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // The host's "Beenden" ends the sound with the screen.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("out = []; share({ video: true, audio: true })");
        var stopped = await session.NextMessageAsync<DisplayCaptureRequested>();
        await session.SendAsync(new DisplayCaptureAnswered(Page, stopped.RequestId, screen with { SystemAudio = true }));
        await session.WaitForAsync("window.got ?? ''", "1|1|System Audio|48000/2/false/false");
        await session.SendAsync(new StopMediaCapture(Page, ScreenOnly: true));
        Assert.Equal("audio ended,video ended", await session.WaitForAsync("out.slice().sort().join(',')", "audio ended,video ended"));
        Assert.False(capture.SystemAudioOpen);
        Assert.Equal(new DisplayCaptureEnded(Page, stopped.RequestId), await session.NextMessageAsync<DisplayCaptureEnded>());

        // Without audio, or with systemAudio "exclude", the host is not asked to offer the sound; an allowed sound is not opened.
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share({ video: true, audio: true, systemAudio: 'exclude' })");
        var excluded = await session.NextMessageAsync<DisplayCaptureRequested>();
        Assert.False(excluded.Audio);
        await session.SendAsync(new DisplayCaptureAnswered(Page, excluded.RequestId, screen with { SystemAudio = true }));
        Assert.Equal("1|0||", await session.WaitForAsync("window.got ?? ''", "1|0||"));
        Assert.False(capture.SystemAudioOpen);
        await session.EvaluateAsync("stream.getVideoTracks()[0].stop()");
        await session.ClickAsync(origin);
        await session.EvaluateAsync("share({ video: true })");
        Assert.False((await session.NextMessageAsync<DisplayCaptureRequested>()).Audio);
    }

    [Fact]
    public async Task A_permissions_policy_and_an_insecure_context_are_refused_without_asking()
    {
        var capture = new TestCaptureBackend();
        const string Request = "navigator.mediaDevices.getUserMedia({video:true}).then(() => window.result = 'granted', e => window.result = e.name)";
        await using (var session = await MediaTests.Session.OpenAsync(string.Empty, headers: [("Permissions-Policy", "camera=(), display-capture=()")], capture: capture))
        {
            await session.EvaluateAsync(Request);
            Assert.Equal("NotAllowedError", await session.WaitForAsync("window.result ?? ''", "NotAllowedError"));
            Assert.Empty(session.Seen.OfType<PermissionRequested>());

            // getDisplayMedia (#1515): the policy refuses it without asking the host, before the user gesture is looked at (Screen
            // Capture §5.1), and with one.
            await session.EvaluateAsync("navigator.mediaDevices.getDisplayMedia({ video: false }).then(() => window.screen = 'granted', e => window.screen = e.name)");
            Assert.Equal("NotAllowedError", await session.WaitForAsync("window.screen ?? ''", "NotAllowedError"));
            await session.ClickAsync(new Primitives.Point(5, 5));
            await session.EvaluateAsync("window.screen = ''; navigator.mediaDevices.getDisplayMedia().then(() => window.screen = 'granted', e => window.screen = e.name)");
            Assert.Equal("NotAllowedError", await session.WaitForAsync("window.screen ?? ''", "NotAllowedError"));
            Assert.Empty(session.Seen.OfType<DisplayCaptureRequested>());
        }

        // http://site.test is no secure context; mediaDevices is there, and getUserMedia is refused.
        await using var insecure = await TextSelectionTests.Session.OpenAsync(string.Empty, http: new Pages(), url: "http://site.test/", scripts: true);
        var log = new List<string>(insecure.Received.OfType<ConsoleMessage>().Select(m => m.Text));
        for (var i = 0; i < 200 && !log.Any(l => l.StartsWith("result|", StringComparison.Ordinal)); i++)
        {
            log.AddRange((await insecure.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text));
        }

        Assert.Contains("insecure|true|false", log);
        Assert.Contains("result|NotAllowedError", log);
        Assert.Empty(insecure.Received.OfType<PermissionRequested>());
        Assert.Empty(capture.Open);
    }

    // The screenshot once the page's frame shows the capture's colour at (x, y). The capture presents a frame when it opens,
    // and a page frame comes only when something changed: the one with the video may already have been taken while the test
    // waited for the video's state. So each attempt first has the capture present a new frame, which gives a new page frame.
    private static async Task ScreenshotShowingAsync(MediaTests.Session session, TestCaptureBackend capture, string? name, int x, int y,
        (byte B, byte G, byte R) color)
    {
        while (true)
        {
            capture.PushFrames();
            var (pixels, stride) = await session.ScreenshotAsync(name);
            var at = y * stride + x * 4;
            if ((pixels[at], pixels[at + 1], pixels[at + 2]) == color)
            {
                return;
            }
        }
    }

    /// <summary>The page of the insecure context for every URL, as text/html.</summary>
    private sealed class Pages : Net.IHttpTransport
    {
        public Task<Net.HttpResponse> SendAsync(Net.HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new Net.HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            return Task.FromResult(new Net.HttpResponse
            {
                Url = request.Url, Status = 200, StatusText = "OK", Headers = headers, Protocol = Net.HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes("<script>console.log('insecure|' + (navigator.mediaDevices instanceof MediaDevices) + '|' + isSecureContext);"
                    + "navigator.mediaDevices.getUserMedia({video:true}).then(() => console.log('result|granted'), e => console.log('result|' + e.name));</script>")),
            });
        }
    }
}
