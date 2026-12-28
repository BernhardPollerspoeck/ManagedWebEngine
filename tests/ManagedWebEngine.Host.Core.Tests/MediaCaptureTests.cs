using ManagedWebEngine.Host;
using ManagedWebEngine.Host.ScreenCapture;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The page's camera and microphone state in the web view core (#1506): it follows the engine's MediaCaptureStateChanged (on
/// with the first running track, off after the last), StopMediaCapture asks the engine to end them, a crash ends them, and the
/// device the person chose in the permission prompt goes back with the answer. Screen sharing (#1515): the page's request is
/// answered with the handler's choice (deferred or not, none without a handler), the portal session of a choice stays open
/// until the engine says that share ended (or the page crashed), IsScreenShared follows the state, StopScreenSharing ends
/// only the screen, and SetSource describes a chosen source.
/// </summary>
public sealed class MediaCaptureTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task The_indicator_comes_with_the_first_track_and_goes_with_the_last()
    {
        await using var harness = CoreHarness.Start();
        var changes = new List<(bool Camera, bool Microphone, string? Origin)>();
        harness.Core.MediaCaptureChanged += (_, _) =>
            changes.Add((harness.Core.IsCameraActive, harness.Core.IsMicrophoneActive, harness.Core.MediaCaptureOrigin));

        // Nothing runs: stopping sends nothing.
        harness.Core.StopMediaCapture();
        Assert.DoesNotContain(harness.Engine.Sent, m => m is StopMediaCapture);

        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", Camera: true, Microphone: false));
        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", Camera: true, Microphone: true));
        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", Camera: true, Microphone: true));
        Assert.Equal([(true, false, "https://meet.test"), (true, true, "https://meet.test")], changes);

        harness.Core.StopMediaCapture();
        Assert.Equal(new StopMediaCapture(Page), harness.Engine.Sent[^1]);
        harness.Deliver(new MediaCaptureStateChanged(Page, string.Empty, Camera: false, Microphone: false));
        Assert.Equal((false, false, null), changes[^1]);
        Assert.False(harness.Core.IsCameraActive || harness.Core.IsMicrophoneActive);

        // A crash ends the tracks with the page.
        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", Camera: false, Microphone: true));
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        Assert.Equal([(true, false, "https://meet.test"), (true, true, "https://meet.test"), (false, false, null),
            (false, true, "https://meet.test"), (false, false, null)], changes);
    }

    [Fact]
    public async Task The_chosen_device_goes_back_with_the_answer_and_only_an_offered_one()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.PermissionRequested += (_, e) =>
        {
            Assert.Equal(["cam-1", "cam-2", "mic-1"], e.Devices.Select(d => d.Id));
            e.ChosenDevices.Add("cam-2");
            e.ChosenDevices.Add("not-offered");
            e.Allow = true;
        };

        harness.Deliver(new PermissionRequested(Page, 7, "https://meet.test", [PermissionKind.Camera, PermissionKind.Microphone], Devices:
        [
            new CaptureDeviceChoice(PermissionKind.Camera, "cam-1", "Camera 1"), new CaptureDeviceChoice(PermissionKind.Camera, "cam-2", "Camera 2"),
            new CaptureDeviceChoice(PermissionKind.Microphone, "mic-1", "Microphone"),
        ]));
        var answer = Assert.IsType<PermissionAnswered>(harness.Engine.Sent[^1]);
        Assert.True(answer.Allowed);
        Assert.Equal(["cam-2"], answer.Devices!.Select(d => d.Id));
    }

    [Fact]
    public async Task A_screen_share_is_answered_with_the_choice_and_its_session_ends_with_the_share()
    {
        await using var harness = CoreHarness.Start();

        // Without a handler: no source.
        harness.Deliver(new DisplayCaptureRequested(Page, 1, "https://meet.test"));
        Assert.Equal(new DisplayCaptureAnswered(Page, 1, null), harness.Engine.Sent[^1]);

        // The handler defers until the person chose; the answer carries the source, the session is kept.
        WebViewDisplayCaptureEventArgs? pending = null;
        harness.Core.DisplayCaptureRequested += (_, e) =>
        {
            e.GetDeferral();
            pending = e;
        };
        harness.Deliver(new DisplayCaptureRequested(Page, 2, "https://meet.test", "never"));
        Assert.Equal(("https://meet.test", "never"), (pending!.Origin, pending.Cursor));
        Assert.Single(harness.Engine.Sent.OfType<DisplayCaptureAnswered>());
        var first = new Session();
        var screen = new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Monitor, "Bildschirm", Width: 640, Height: 480);
        pending.Source = screen;
        pending.KeepAlive = first;
        pending.Complete();
        harness.Context.RunPending();
        Assert.Equal(new DisplayCaptureAnswered(Page, 2, screen), harness.Engine.Sent[^1]);

        // The share runs: shown, and "Beenden" ends only the screen.
        var changes = 0;
        harness.Core.MediaCaptureChanged += (_, _) => changes++;
        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", false, false, Screen: true));
        Assert.True(harness.Core.IsScreenShared);
        Assert.Equal("https://meet.test", harness.Core.MediaCaptureOrigin);
        harness.Core.StopScreenSharing();
        Assert.Equal(new StopMediaCapture(Page, ScreenOnly: true), harness.Engine.Sent[^1]);

        // A second choice while the first runs; the first's end lets go of its session only.
        var second = new Session();
        harness.Deliver(new DisplayCaptureRequested(Page, 3, "https://meet.test"));
        pending.Source = screen;
        pending.KeepAlive = second;
        pending.Complete();
        harness.Context.RunPending();
        harness.Deliver(new DisplayCaptureEnded(Page, 2));
        harness.Deliver(new MediaCaptureStateChanged(Page, "https://meet.test", false, false, Screen: true));
        Assert.Equal((1, 0), (first.Disposed, second.Disposed));

        // A cancelled choice keeps nothing; a crash ends the running share and its session.
        var cancelled = new Session();
        harness.Deliver(new DisplayCaptureRequested(Page, 4, "https://meet.test"));
        pending.KeepAlive = cancelled;
        pending.Source = null;
        pending.Complete();
        harness.Context.RunPending();
        Assert.Equal(new DisplayCaptureAnswered(Page, 4, null), harness.Engine.Sent[^1]);
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        Assert.Equal((1, 1, 1), (first.Disposed, second.Disposed, cancelled.Disposed));
        Assert.False(harness.Core.IsScreenShared);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void SetSource_describes_a_portal_share_an_X11_window_and_an_X11_monitor()
    {
        var path = Path.GetTempFileName();
        try
        {
            var args = new WebViewDisplayCaptureEventArgs("https://meet.test", "always", (_, _) => { });
            using var remote = File.OpenHandle(path);
            var portal = new PipeWireCaptureSource(ScreenCaptureKind.Window, 1280, 720, remote, 57, "/session/57", () => ValueTask.CompletedTask);
            args.SetSource(portal);
            Assert.Equal(new DisplayCaptureSource(DisplayCaptureSourceKind.PipeWire, DisplaySurface.Window, "Fenster", portal.RemoteDescriptor, 57,
                Width: 1280, Height: 720), args.Source);
            Assert.Same(portal, args.KeepAlive);

            var window = new ScreenCaptureCandidate(ScreenCaptureKind.Window, 0x600003, "Terminal", 0, 0, 800, 600, null).ToSource();
            args.SetSource(window);
            Assert.Equal(new DisplayCaptureSource(DisplayCaptureSourceKind.X11, DisplaySurface.Window, "Terminal", Window: 0x600003, Width: 800, Height: 600),
                args.Source);
            var monitor = new ScreenCaptureCandidate(ScreenCaptureKind.Monitor, 0x1e1, "DP-1", 1920, 0, 1920, 1080, null).ToSource();
            args.SetSource(monitor);
            // A monitor: its area of the screen, not the whole screen.
            Assert.Equal(new DisplayCaptureSource(DisplayCaptureSourceKind.X11, DisplaySurface.Monitor, "DP-1", Window: 0, Width: 1920, Height: 1080,
                X: 1920, Y: 0),
                args.Source);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A kept-open choice that counts how often it was let go of.</summary>
    private sealed class Session : IAsyncDisposable
    {
        public int Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed++;
            return ValueTask.CompletedTask;
        }
    }
}
