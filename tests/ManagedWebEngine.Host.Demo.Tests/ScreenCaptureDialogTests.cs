using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ManagedWebEngine.Host.Avalonia;
using ManagedWebEngine.Host.ScreenCapture;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>
/// The own choice of a screen share's source of an X11 session (#1513), the web view package's dialog the demo opens with
/// "Bildschirm teilen…": its tabs, "Teilen" only with a selection, the answer of Teilen and Abbrechen, and the screenshot
/// screenshots/demo/screen-capture-dialog.png of the tab "Fenster" with a window selected; and the demo's "Bildschirm teilen…":
/// its notice, the previous share ended before the next choice, no second choice while one is open, a source chosen after
/// the window closed ended at once; the question on the system's sound after the portal (#1516) with the screenshot
/// screenshots/demo/system-audio-question.png.
/// </summary>
public sealed class ScreenCaptureDialogTests
{
    private static readonly ScreenCaptureCandidate[] Candidates =
    [
        new(ScreenCaptureKind.Monitor, 0x1a1, "DP-1", 0, 0, 1920, 1080, Preview(320, 180, 0x2b5797)),
        new(ScreenCaptureKind.Monitor, 0x1a1, "HDMI-1", 1920, 0, 1280, 1024, Preview(225, 180, 0x1e7145)),
        new(ScreenCaptureKind.Window, 0x400001, "Editor – notes.txt", 0, 0, 1024, 768, Preview(240, 180, 0xe3a21a)),
        new(ScreenCaptureKind.Window, 0x600003, "Terminal", 0, 0, 800, 600, Preview(240, 180, 0x603cba)),
        new(ScreenCaptureKind.Window, 0x800005, "Ohne Vorschau", 0, 0, 640, 480, null),
    ];

    [Fact]
    public async Task The_dialog_lists_monitors_and_windows_in_their_tabs_and_shares_the_selected_source()
    {
        var file = await WindowScreenshotTests.Session.Dispatch(async () =>
        {
            var owner = new Window { Width = 200, Height = 100 };
            owner.Show();
            // A page's getDisplayMedia (#1515): the question names the asking site; it asked for sound, so "Systemton teilen" is
            // offered (#1516), off until the person turns it on.
            var dialog = new ScreenCaptureDialog(Candidates, "https://meet.example", systemAudio: true);
            var answer = dialog.ShowDialog<ScreenCaptureCandidate?>(owner);
            Pump();

            Assert.Equal("Wählen Sie, was Sie mit https://meet.example teilen möchten.", dialog.Question);
            Assert.Equal(["Ganzer Bildschirm", "Fenster"], dialog.Tabs.Items.Cast<TabItem>().Select(tab => (string)tab.Header!));
            Assert.Equal(["DP-1", "HDMI-1"], dialog.MonitorSources.Select(source => source.Title));
            Assert.Equal(["Editor – notes.txt", "Terminal", "Ohne Vorschau"], dialog.WindowSources.Select(source => source.Title));
            Assert.Equal(0, dialog.Tabs.SelectedIndex);
            Assert.False(dialog.ShareButton.IsEnabled);

            dialog.Select(Candidates[2]);
            Pump();
            Assert.Equal(1, dialog.Tabs.SelectedIndex);
            Assert.True(dialog.ShareButton.IsEnabled);
            Assert.True(dialog.SystemAudioOption.IsVisible);
            Assert.False(dialog.ShareSystemAudio);
            dialog.SystemAudioOption.IsChecked = true;
            Pump();
            Assert.True(dialog.ShareSystemAudio);
            var frame = dialog.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var path = Path.Combine(ScreenshotFolder(), "demo", "screen-capture-dialog.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            frame.Save(path, new PngBitmapEncoderOptions());

            dialog.ShareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Same(Candidates[2], await answer);

            // Abbrechen answers null: the selection is "cancelled". The person's own choice (the menu) names no site.
            var cancelled = new ScreenCaptureDialog(Candidates);
            var none = cancelled.ShowDialog<ScreenCaptureCandidate?>(owner);
            Pump();
            Assert.Equal("Wählen Sie, was Sie teilen möchten.", cancelled.Question);
            Assert.False(cancelled.SystemAudioOption.IsVisible);
            cancelled.SystemAudioOption.IsChecked = true;
            Assert.False(cancelled.ShareSystemAudio);
            cancelled.Select(Candidates[0]);
            cancelled.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Null(await none);
            owner.Close();
            return path;
        }, TestContext.Current.CancellationToken);

        Assert.True(new FileInfo(file).Length > 0);
    }

    // The question after the portal's dialog under Wayland (#1516), with the screenshot demo/system-audio-question.png: "Ton
    // teilen" allows the system's sound, "Ohne Ton", Escape and closing do not.
    [Fact]
    public async Task The_question_after_the_portal_allows_the_system_sound_only_with_ton_teilen()
    {
        var file = await WindowScreenshotTests.Session.Dispatch(async () =>
        {
            var owner = new Window { Width = 200, Height = 100 };
            owner.Show();
            var question = new SystemAudioQuestion("https://meet.example");
            var shared = question.ShowDialog<bool?>(owner);
            Pump();
            Assert.Equal("Systemton teilen?", question.Title);
            Assert.Equal("Auch den Systemton mit https://meet.example teilen?", question.Question);
            var frame = question.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var path = Path.Combine(ScreenshotFolder(), "demo", "system-audio-question.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            frame.Save(path, new PngBitmapEncoderOptions());
            question.ShareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(await shared);

            var without = new SystemAudioQuestion(null);
            var notShared = without.ShowDialog<bool?>(owner);
            Pump();
            Assert.Equal("Auch den Systemton teilen?", without.Question);
            without.WithoutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(await notShared);

            var escaped = new SystemAudioQuestion(null);
            var escape = escaped.ShowDialog<bool?>(owner);
            Pump();
            escaped.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump();
            Assert.False(await escape);

            var closed = new SystemAudioQuestion(null);
            var close = closed.ShowDialog<bool?>(owner);
            Pump();
            closed.Close();
            Pump();
            Assert.Null(await close);
            owner.Close();
            return path;
        }, TestContext.Current.CancellationToken);

        Assert.True(new FileInfo(file).Length > 0);
    }

    // Where the system's sound was offered and a source chosen (#1516): the own dialog's option under X11, else the question
    // after the portal; not offered or nothing chosen asks nothing.
    [Fact]
    public async Task The_selection_takes_the_system_sound_from_the_own_dialog_or_else_from_the_question()
    {
        await WindowScreenshotTests.Session.Dispatch(async () =>
        {
            var chosen = new ScreenCaptureSelection(ScreenCaptureStatus.Selected, Candidates[0].ToSource());
            var asked = 0;
            Task<bool> Ask()
            {
                asked++;
                return Task.FromResult(true);
            }

            Assert.False((await ScreenCaptureDialog.WithSystemAudioAsync(chosen, offered: false, null, Ask)).SystemAudio);
            Assert.Same(ScreenCaptureSelection.Cancelled, await ScreenCaptureDialog.WithSystemAudioAsync(ScreenCaptureSelection.Cancelled, offered: true, null, Ask));
            Assert.Equal(0, asked);

            // Under Wayland (no own dialog) the question answers.
            Assert.True((await ScreenCaptureDialog.WithSystemAudioAsync(chosen, offered: true, null, Ask)).SystemAudio);
            Assert.Equal(1, asked);

            // Under X11 the own dialog's option, off until turned on; no question.
            var dialog = new ScreenCaptureDialog(Candidates, "https://meet.example", systemAudio: true);
            Assert.False((await ScreenCaptureDialog.WithSystemAudioAsync(chosen, offered: true, dialog, Ask)).SystemAudio);
            dialog.SystemAudioOption.IsChecked = true;
            Assert.True((await ScreenCaptureDialog.WithSystemAudioAsync(chosen, offered: true, dialog, Ask)).SystemAudio);
            Assert.Equal(1, asked);
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Share_screen_in_the_demo_names_the_source_ends_the_previous_one_and_ends_one_chosen_after_closing()
    {
        await using var connection = new ScriptedEngineConnection();
        var folder = Directory.CreateTempSubdirectory("mwe-share-");
        try
        {
            await WindowScreenshotTests.Session.Dispatch(async () =>
            {
                var window = new MainWindow(connection, null) { Width = 800, Height = 600 };
                window.Show();
                var first = PipeWire(folder, 41);
                var choice = new TaskCompletionSource<ScreenCaptureSelection>();
                var choices = 0;
                window.ScreenCaptureChooser = () =>
                {
                    choices++;
                    return choice.Task;
                };

                // The portal's answer is out: a second click starts no second choice.
                var sharing = window.ShareScreenAsync();
                Assert.False(window.ShareScreenMenuItem.IsEnabled);
                await window.ShareScreenAsync();
                choice.SetResult(new ScreenCaptureSelection(ScreenCaptureStatus.Selected, first));
                await sharing;
                Assert.Equal(1, choices);
                Assert.True(window.ShareScreenMenuItem.IsEnabled);
                Assert.Same(first, window.ScreenCapture);
                Assert.Equal("Freigabe gewählt: Fenster, 1280 × 720 (PipeWire-Knoten 41)", window.Notice);

                // The next choice ends the previous share first; a cancelled one leaves no source and no notice.
                choice = new TaskCompletionSource<ScreenCaptureSelection>();
                choice.SetResult(ScreenCaptureSelection.Cancelled);
                await window.ShareScreenAsync();
                Assert.True(first.IsClosed);
                Assert.Null(window.ScreenCapture);
                Assert.Null(window.Notice);

                // A source that arrives after the window closed is ended at once.
                var late = PipeWire(folder, 42);
                choice = new TaskCompletionSource<ScreenCaptureSelection>();
                sharing = window.ShareScreenAsync();
                window.Close();
                choice.SetResult(new ScreenCaptureSelection(ScreenCaptureStatus.Selected, late));
                await sharing;
                Assert.True(late.IsClosed);
                Assert.Null(window.ScreenCapture);
                return true;
            }, TestContext.Current.CancellationToken);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task A_page_s_getDisplayMedia_opens_the_choice_every_time_and_gets_the_chosen_source()
    {
        await using var connection = new ScriptedEngineConnection();
        var folder = Directory.CreateTempSubdirectory("mwe-display-");
        try
        {
            await WindowScreenshotTests.Session.Dispatch(async () =>
            {
                var window = new MainWindow(connection, null) { Width = 800, Height = 600 };
                window.Show();
                var asked = new List<(string Origin, bool ShowCursor, bool Audio)>();
                var next = ScreenCaptureSelection.Cancelled;
                window.DisplayCaptureChooser = (origin, showCursor, audio) =>
                {
                    asked.Add((origin, showCursor, audio));
                    return Task.FromResult(next);
                };

                // Cancelled: the page gets no source.
                var answers = new List<(DisplayCaptureSource? Source, IAsyncDisposable? KeepAlive)>();
                await window.ChooseDisplayCaptureAsync(new WebViewDisplayCaptureEventArgs("https://meet.example", "never", (s, k) => answers.Add((s, k))));

                // Asked again: the portal's window with its remote, kept open by the web view while it is shared; the page asked
                // for sound and the person allowed the system's (#1516).
                var portal = PipeWire(folder, 43);
                next = new ScreenCaptureSelection(ScreenCaptureStatus.Selected, portal) { SystemAudio = true };
                await window.ChooseDisplayCaptureAsync(new WebViewDisplayCaptureEventArgs("https://meet.example", "always", (s, k) => answers.Add((s, k)), audio: true));
                window.Close();

                Assert.Equal([("https://meet.example", false, false), ("https://meet.example", true, true)], asked);
                Assert.Equal((null, null), answers[0]);
                Assert.Equal(new DisplayCaptureSource(DisplayCaptureSourceKind.PipeWire, DisplaySurface.Window, "Fenster", portal.RemoteDescriptor, 43,
                    Width: 1280, Height: 720, SystemAudio: true), answers[1].Source);
                Assert.Same(portal, answers[1].KeepAlive);
                await portal.DisposeAsync();
                return true;
            }, TestContext.Current.CancellationToken);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void The_demo_names_the_chosen_source_in_its_notice()
    {
        Assert.Equal("Freigabe gewählt: Fenster „Terminal“, 800 × 600 (X11)",
            MainWindow.Describe(new ScreenCaptureSelection(ScreenCaptureStatus.Selected, Candidates[3].ToSource())));
        Assert.Equal("Freigabe gewählt: Bildschirm „DP-1“, 1920 × 1080 (X11)",
            MainWindow.Describe(new ScreenCaptureSelection(ScreenCaptureStatus.Selected, Candidates[0].ToSource())));
        Assert.Null(MainWindow.Describe(ScreenCaptureSelection.Cancelled));
        Assert.StartsWith("Bildschirm teilen ist hier nicht möglich", MainWindow.Describe(ScreenCaptureSelection.NotAvailable), StringComparison.Ordinal);
    }

    // A portal source on a file of the test's folder as its remote; closing it needs no bus.
    private static PipeWireCaptureSource PipeWire(DirectoryInfo folder, uint node)
    {
        var path = Path.Combine(folder.FullName, $"remote-{node}");
        File.WriteAllBytes(path, [0]);
        return new PipeWireCaptureSource(ScreenCaptureKind.Window, 1280, 720, File.OpenHandle(path), node, $"/session/{node}",
            () => ValueTask.CompletedTask);
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    // A preview: a coloured desktop with a light title bar and a window block, as a screen's thumbnail looks.
    private static ScreenCaptureThumbnail Preview(int width, int height, int rgb)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var bar = y < height / 10;
                var block = x > width / 5 && x < width * 4 / 5 && y > height / 4 && y < height * 3 / 4;
                var colour = bar ? 0xf0f0f0 : block ? 0xffffff : rgb;
                var at = (y * width + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)colour, (byte)(colour >> 8), (byte)(colour >> 16), 255);
            }
        }

        return new ScreenCaptureThumbnail(width, height, pixels);
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
