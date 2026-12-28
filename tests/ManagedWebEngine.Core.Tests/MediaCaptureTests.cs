using System.Text;
using System.Text.Json;
using ManagedWebEngine.Host;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// getUserMedia through the real stack (#1506) with the test capture backend: the preview of the chosen camera in a video
/// through srcObject, constraints and OverconstrainedError (before any question), the device choice of the prompt, the switch
/// to another camera with applyConstraints, clone, stop freeing the device, the host's StopMediaCapture ending the rest with
/// ended, the capture state messages, devicechange, and the refusal of a Permissions Policy and of an insecure context.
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
        // The camera presents another frame, so a frame follows that shows it: the first one may already have been acknowledged
        // while the state was polled, and without a change no frame comes. Only the Jint case writes the screenshot, so the two
        // cases never write the same file.
        capture.PushFrames();
        var (pixels, stride) = await session.ScreenshotAsync(engine == "jint" ? "capture-preview.png" : null);
        var at = 120 * stride + 160 * 4;
        Assert.Equal(TestCaptureBackend.ColorOf(TestCaptureBackend.SecondCamera), (pixels[at], pixels[at + 1], pixels[at + 2]));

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
    public async Task A_permissions_policy_and_an_insecure_context_are_refused_without_asking()
    {
        var capture = new TestCaptureBackend();
        const string Request = "navigator.mediaDevices.getUserMedia({video:true}).then(() => window.result = 'granted', e => window.result = e.name)";
        await using (var session = await MediaTests.Session.OpenAsync(string.Empty, headers: [("Permissions-Policy", "camera=()")], capture: capture))
        {
            await session.EvaluateAsync(Request);
            Assert.Equal("NotAllowedError", await session.WaitForAsync("window.result ?? ''", "NotAllowedError"));
            Assert.Empty(session.Seen.OfType<PermissionRequested>());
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
