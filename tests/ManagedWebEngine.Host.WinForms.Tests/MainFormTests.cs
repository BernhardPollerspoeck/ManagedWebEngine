using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.WinForms.Demo;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Host.WinForms.Tests.WinFormsHarness;

namespace ManagedWebEngine.Host.WinForms.Tests;

/// <summary>
/// The WinForms sample window: its logic against the scripted engine (links, back and forward, zoom keys, F12 docking the
/// inspector) and the start page with the real engine of DemoEngine.cs, saved as the screenshot <c>screenshots/winforms/start-page.png</c>
/// (DrawToBitmap of the window; it opens off to the side of the screen for the time of the test).
/// </summary>
public sealed class MainFormTests
{
    private static readonly PageId Page = new(1);

    [Fact]
    public void Zoom_steps_and_window_title_follow_the_avalonia_demo()
    {
        Assert.Equal(1.1, MainForm.ZoomIn(1));
        Assert.Equal(0.9, MainForm.ZoomOut(1));
        Assert.Equal(5, MainForm.ZoomIn(5));
        Assert.Equal(0.25, MainForm.ZoomOut(0.25));
        Assert.Equal(MainForm.WindowProductName, MainForm.WindowTitleFor(" "));
        Assert.Equal($"Start - {MainForm.WindowProductName}", MainForm.WindowTitleFor(" Start "));
    }

    [Fact]
    public void The_sample_follows_links_goes_back_and_forward_and_zooms() => RunOnUiThread(() =>
    {
        var engine = new ScriptedEngineConnection();
        using var form = new MainForm(engine, "https://start.test/") { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        form.Show();
        Pump(() => engine.Sent.OfType<Navigate>().Any());
        var view = form.WebView;

        DeliverAndWait(view, engine, new LinkClicked(Page, "https://start.test/docs"));
        Assert.Equal("https://start.test/docs", engine.Sent.OfType<Navigate>().Last().Url);
        Assert.Equal("https://start.test/docs", form.Address.Text);
        Assert.True(form.BackButton.Enabled);

        form.BackButton.PerformClick();
        Assert.Equal("https://start.test/", engine.Sent.OfType<Navigate>().Last().Url);
        Assert.True(form.ForwardButton.Enabled);
        Assert.True(form.HandleShortcut(Keys.Alt | Keys.Right));
        Assert.Equal("https://start.test/docs", engine.Sent.OfType<Navigate>().Last().Url);

        Assert.True(form.HandleShortcut(Keys.Control | Keys.Oemplus));
        Assert.Equal(1.1, view.ZoomFactor);
        Assert.True(form.HandleShortcut(Keys.Control | Keys.D0));
        Assert.Equal(1, view.ZoomFactor);
        // F12 docks the inspector below the page, opens it on the page's connection, and closes it again.
        Assert.True(form.PageArea.Panel2Collapsed);
        Assert.True(form.HandleShortcut(Keys.F12));
        Assert.False(form.PageArea.Panel2Collapsed);
        Assert.True(form.DevTools.IsInspectorOpen);
        Assert.Contains(new SetInspectorEnabled(Page, true), engine.Sent);
        Assert.True(form.HandleShortcut(Keys.F12));
        Assert.True(form.PageArea.Panel2Collapsed);
        Assert.False(form.DevTools.IsInspectorOpen);
        Assert.Equal(new SetInspectorEnabled(Page, false), engine.Sent[^1]);
        Assert.False(form.HandleShortcut(Keys.A));
        // Ctrl+P opens the print dialog (#1304), here a fake, with the page's title as the job's name.
        var printed = new List<SystemPrintOptions?>();
        form.Printer = options =>
        {
            printed.Add(options);
            return Task.FromResult(SystemPrintResult.Cancelled);
        };
        Assert.True(form.HandleShortcut(Keys.Control | Keys.P));
        Assert.Equal(view.Title, Assert.Single(printed)!.Title);

        DeliverAndWait(view, engine, new TitleChanged(Page, "Docs"));
        Assert.Equal($"Docs - {MainForm.WindowProductName}", form.Text);
        form.Close();
        engine.Complete();
    });

    [Fact]
    public void The_sample_loads_the_start_page_with_the_real_engine() => RunOnUiThread(() =>
    {
        var connection = DemoEngine.Start();
        try
        {
            using var form = new MainForm(connection, Program.StartPageUrl)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ClientSize = new Size(1000, 700),
            };
            form.Show();
            var view = form.WebView;
            Pump(() => view.Core.Frame is not null && !view.IsLoading && view.Title.Length > 0, seconds: 60);
            Assert.Equal(Program.StartPageUrl, view.Source);
            Assert.StartsWith("Start", view.Title);

            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
            var folder = Path.Combine(ScreenshotFolder, "winforms");
            Directory.CreateDirectory(folder);
            bitmap.Save(Path.Combine(folder, "start-page.png"), ImageFormat.Png);
            form.Close();
        }
        finally
        {
            connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }
    });

    private static void DeliverAndWait(WebView view, ScriptedEngineConnection engine, EngineMessage message)
    {
        var handled = false;
        void OnMessage(object? sender, EngineMessage received) => handled |= ReferenceEquals(received, message);
        view.EngineMessageReceived += OnMessage;
        engine.Deliver(message);
        Pump(() => handled);
        Application.DoEvents();
        view.EngineMessageReceived -= OnMessage;
    }
}
