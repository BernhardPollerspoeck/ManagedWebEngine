using Avalonia;
using Avalonia.Threading;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo window: <c>ManagedWebEngine.Host.Demo [--in-process | --no-sandbox] [--script-engine il|jint] [url-or-file]</c>;
/// without a URL the built-in start page opens. The engine runs in renderer processes (#1488, the renderer program, one per
/// page), sandboxed (Windows: the AppContainer; Linux: namespaces, seccomp filter and Landlock) unless --no-sandbox turns it off
/// (to debug the renderer), and with a memory limit per renderer; with --in-process it runs in the demo's own process.
/// --script-engine jint runs the pages on Jint (#1473), il (the default since #1498) on the own JavaScript engine Script.IL.
/// </summary>
internal static class Program
{
    /// <summary>The built-in start page next to the program.</summary>
    public static string StartPageUrl => new Uri(Path.Combine(AppContext.BaseDirectory, "StartPage.html")).AbsoluteUri;

    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            DemoLog.Error("Unhandled exception.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            DemoLog.Error("Unobserved task exception.", e.Exception);
            e.SetObserved();
        };

        return BuildAvaloniaApp()
            .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                DemoLog.Error("Unhandled exception on the UI thread.", e.Exception);
                e.Handled = true;
            })
            .StartWithClassicDesktopLifetime(args);
    }

    // Also used by the Avalonia designer.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
