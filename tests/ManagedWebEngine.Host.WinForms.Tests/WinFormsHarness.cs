using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ManagedWebEngine.Host.WinForms.Tests;

/// <summary>
/// Runs a test on its own STA thread with a WinForms message loop (Application.DoEvents), as a WinForms UI thread: the web
/// view's core posts the engine's messages to the WindowsFormsSynchronizationContext of that thread.
/// </summary>
internal static class WinFormsHarness
{
    public static void RunOnUiThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                test();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo(failure);
        }
    }

    /// <summary>Runs the message loop until <paramref name="done"/> holds (at most <paramref name="seconds"/> s).</summary>
    public static void Pump(Func<bool> done, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            Application.DoEvents();
            if (done())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the window.");
            Thread.Sleep(2);
        }
    }

    /// <summary>Sends a window message, as Windows does (the control's WndProc handles it).</summary>
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    public static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    /// <summary>The folder the screenshots go to (tests/run-autotest.sh sets it; otherwise next to the tests).</summary>
    public static string ScreenshotFolder =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

    private static void ExceptionDispatchInfo(Exception failure) =>
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
}
