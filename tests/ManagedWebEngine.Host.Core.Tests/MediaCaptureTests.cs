using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The page's camera and microphone state in the web view core (#1506): it follows the engine's MediaCaptureStateChanged (on
/// with the first running track, off after the last), StopMediaCapture asks the engine to end them, a crash ends them, and the
/// device the person chose in the permission prompt goes back with the answer.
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
}
