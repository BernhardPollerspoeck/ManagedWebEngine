using ManagedWebEngine.Host.ScreenCapture;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The choice of a screen share's source (#1513): the ScreenCast portal's flow against a fake session bus (shared, cancelled,
/// no portal) and the closing of its session, the session type that picks portal or own dialog, and the X11 source list
/// over a fake X11 source with its previews.
/// </summary>
public sealed class ScreenCaptureTests
{
    [Fact]
    public async Task The_portal_shares_a_window_with_its_pipewire_remote_and_node_and_closing_ends_the_session()
    {
        await using var bus = new FakePortalBus(FakePortalBus.ScreenCast.Shares);

        var selection = await PortalScreenCast.SelectAsync(new ScreenCaptureOptions { OwnerWindow = 0x3a00007, ShowCursor = false }, bus.Address);

        Assert.Equal(ScreenCaptureStatus.Selected, selection.Status);
        var source = Assert.IsType<PipeWireCaptureSource>(selection.Source);
        Assert.Equal((ScreenCaptureKind.Window, 57u, 1280, 720), (source.Kind, source.NodeId, source.Width, source.Height));
        // The remote is the descriptor the portal sent: it reads the fake's file.
        var read = new byte[16];
        using (var remote = new Microsoft.Win32.SafeHandles.SafeFileHandle(source.RemoteDescriptor, ownsHandle: false))
        {
            Assert.Equal(FakePortalBus.RemoteContent.ToArray(), read[..RandomAccess.Read(remote, read, 0)]);
        }

        var count = RandomAccess.Read(source.Remote, read, 0);
        Assert.Equal(FakePortalBus.RemoteContent.ToArray(), read[..count]);

        // The calls as the portal read them: one source of both kinds, the cursor hidden, the window as parent of the dialog.
        var session = (string)bus.ScreenCastCalls["SelectSources"][0];
        Assert.Equal(source.SessionHandle, session);
        Assert.StartsWith("/org/freedesktop/portal/desktop/session/1_42/mwe", session, StringComparison.Ordinal);
        var select = (Dictionary<string, object>)bus.ScreenCastCalls["SelectSources"][1];
        Assert.Equal((3u, false, 1u), ((uint)select["types"], (bool)select["multiple"], (uint)select["cursor_mode"]));
        Assert.False(select.ContainsKey("persist_mode"));
        Assert.Equal((session, "x11:3a00007"), ((string)bus.ScreenCastCalls["Start"][0], (string)bus.ScreenCastCalls["Start"][1]));
        Assert.Equal(session, (string)bus.ScreenCastCalls["OpenPipeWireRemote"][0]);

        // The session stays open until the share ends.
        Assert.Null(bus.ClosedSession);
        Assert.False(source.IsClosed);
        await source.DisposeAsync();
        Assert.True(source.IsClosed);
        Assert.Equal(session, bus.ClosedSession);
        Assert.True(source.Remote.IsClosed);
    }

    [Fact]
    public async Task A_cancelled_portal_dialog_is_cancelled_and_closes_the_session()
    {
        await using var bus = new FakePortalBus(FakePortalBus.ScreenCast.Cancels);

        var selection = await PortalScreenCast.SelectAsync(new ScreenCaptureOptions { Windows = false }, bus.Address);

        Assert.Equal(ScreenCaptureSelection.Cancelled, selection);
        Assert.Equal((1u, 2u), ((uint)((Dictionary<string, object>)bus.ScreenCastCalls["SelectSources"][1])["types"],
            (uint)((Dictionary<string, object>)bus.ScreenCastCalls["SelectSources"][1])["cursor_mode"]));
        Assert.False(bus.ScreenCastCalls.ContainsKey("OpenPipeWireRemote"));
        Assert.Equal((string)bus.ScreenCastCalls["SelectSources"][0], bus.ClosedSession);
    }

    [Fact]
    public async Task Without_a_portal_or_a_bus_sharing_is_not_available()
    {
        await using var bus = new FakePortalBus(FakePortalBus.ScreenCast.Missing);

        Assert.Equal(ScreenCaptureSelection.NotAvailable, await PortalScreenCast.SelectAsync(new ScreenCaptureOptions(), bus.Address));
        Assert.Equal(ScreenCaptureSelection.NotAvailable, await PortalScreenCast.SelectAsync(new ScreenCaptureOptions(), null));
        Assert.Equal(ScreenCaptureSelection.NotAvailable, await PortalScreenCast.SelectAsync(new ScreenCaptureOptions(),
            $"unix:path={Path.Combine(Path.GetTempPath(), $"mwe-no-bus-{Guid.NewGuid():N}")}"));
        // Neither monitors nor windows: nothing to choose.
        Assert.Equal(ScreenCaptureSelection.NotAvailable,
            await PortalScreenCast.SelectAsync(new ScreenCaptureOptions { Monitors = false, Windows = false }, "unix:path=/nowhere"));
    }

    [Fact]
    public void Wayland_sessions_use_the_portal_and_x11_sessions_the_own_dialog()
    {
        Assert.Equal(ScreenCaptureSelector.CaptureSession.Portal, ScreenCaptureSelector.SessionOf("wayland", "wayland-0", ":0"));
        // XWayland's DISPLAY does not make it an X11 session.
        Assert.Equal(ScreenCaptureSelector.CaptureSession.Portal, ScreenCaptureSelector.SessionOf(null, "wayland-0", ":0"));
        Assert.Equal(ScreenCaptureSelector.CaptureSession.X11, ScreenCaptureSelector.SessionOf("x11", null, ":0"));
        Assert.Equal(ScreenCaptureSelector.CaptureSession.None, ScreenCaptureSelector.SessionOf("tty", null, null));
    }

    [Fact]
    public async Task The_x11_list_has_the_monitors_primary_first_and_the_shown_titled_windows_newest_first_with_previews()
    {
        var source = new FakeX11Source
        {
            MonitorList = [new X11Monitor("HDMI-1", 1920, 0, 1280, 1024, false), new X11Monitor("DP-1", 0, 0, 1920, 1080, true)],
            Windows =
            {
                [0x100] = new X11Window("Terminal", 800, 600, true),
                [0x200] = new X11Window("Minimised", 800, 600, false),
                [0x300] = new X11Window(string.Empty, 50, 50, true),
                [0x400] = new X11Window("Editor – notes.txt", 1024, 768, true),
            },
        };

        var all = X11CaptureSources.List(source, new ScreenCaptureOptions());

        Assert.Equal([("DP-1", 0, 1920), ("HDMI-1", 1920, 1280)],
            all.Where(c => c.Kind == ScreenCaptureKind.Monitor).Select(c => (c.Title, c.X, c.Width)));
        Assert.All(all.Where(c => c.Kind == ScreenCaptureKind.Monitor), c => Assert.Equal(source.Root, c.Window));
        Assert.Equal([(0x400ul, "Editor – notes.txt"), (0x100ul, "Terminal")],
            all.Where(c => c.Kind == ScreenCaptureKind.Window).Select(c => (c.Window, c.Title)));
        // Every preview fits 320 × 180 with the source's aspect ratio.
        Assert.Equal((320, 180), (all[0].Thumbnail!.Width, all[0].Thumbnail!.Height));
        Assert.Equal((225, 180), (all[1].Thumbnail!.Width, all[1].Thumbnail!.Height));
        Assert.Equal([(source.Root, 1920, 0, 1280, 1024), (0x400ul, 0, 0, 1024, 768)], source.Captured.Where((_, i) => i is 1 or 2));

        // Windows only; and without RandR the whole root window as one monitor.
        Assert.All(X11CaptureSources.List(source, new ScreenCaptureOptions { Monitors = false }), c => Assert.Equal(ScreenCaptureKind.Window, c.Kind));
        source.MonitorList = [];
        var root = Assert.Single(X11CaptureSources.List(source, new ScreenCaptureOptions { Windows = false }));
        Assert.Equal((0, 0, 3200, 1080), (root.X, root.Y, root.Width, root.Height));

        // The dialog's answer: the chosen candidate's source, or cancelled.
        var chosen = all[2];
        var selection = await ScreenCaptureSelector.PickAsync(all, list => Task.FromResult<ScreenCaptureCandidate?>(list[2]));
        var x11 = Assert.IsType<X11CaptureSource>(selection.Source);
        Assert.Equal((ScreenCaptureKind.Window, 0x400ul, "Editor – notes.txt", 1024, 768), (x11.Kind, x11.Window, x11.Title, x11.Width, x11.Height));
        Assert.Equal(ScreenCaptureStatus.Selected, selection.Status);
        Assert.Equal(chosen.Window, x11.Window);
        Assert.Equal(ScreenCaptureSelection.Cancelled, await ScreenCaptureSelector.PickAsync(all, _ => Task.FromResult<ScreenCaptureCandidate?>(null)));
    }

    [Fact]
    public void A_preview_is_scaled_down_by_the_nearest_pixel_and_made_opaque()
    {
        // 4 × 2 pixels with a row padding of 4 bytes: left half blue, right half red, alpha 0 as a 24-bit visual leaves it.
        const int stride = 20;
        var pixels = new byte[stride * 2];
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                pixels[y * stride + x * 4 + (x < 2 ? 0 : 2)] = 200;
            }
        }

        var small = X11CaptureSources.Scale(pixels, 4, 2, stride, 2, 2);

        Assert.Equal((2, 1), (small.Width, small.Height));
        Assert.Equal(new byte[] { 200, 0, 0, 255, 0, 0, 200, 255 }, small.Bgra);
        // Never scaled up.
        Assert.Equal((4, 2), (X11CaptureSources.Scale(pixels, 4, 2, stride, 320, 180).Width, X11CaptureSources.Scale(pixels, 4, 2, stride, 320, 180).Height));
    }

    private sealed class FakeX11Source : IX11Source
    {
        public ulong Root => 0x1a1;

        public int RootWidth => 3200;

        public int RootHeight => 1080;

        public IReadOnlyList<X11Monitor> MonitorList { get; set; } = [];

        public Dictionary<ulong, X11Window> Windows { get; } = [];

        public List<(ulong, int, int, int, int)> Captured { get; } = [];

        public IReadOnlyList<X11Monitor> Monitors() => MonitorList;

        public IReadOnlyList<ulong> ClientWindows() => [.. Windows.Keys];

        public X11Window? Window(ulong window) => Windows.GetValueOrDefault(window);

        public ScreenCaptureThumbnail? Thumbnail(ulong drawable, int x, int y, int width, int height, int maxWidth, int maxHeight)
        {
            Captured.Add((drawable, x, y, width, height));
            return X11CaptureSources.Scale(new byte[width * height * 4], width, height, width * 4, maxWidth, maxHeight);
        }
    }
}
