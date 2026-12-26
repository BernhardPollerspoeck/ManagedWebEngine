using Avalonia;
using Avalonia.Threading;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo window: <c>ManagedWebEngine.Host.Demo [--out-of-process [--no-sandbox]] [--script-engine il|jint] [url-or-file]</c>;
/// without a URL the built-in start page opens, with --out-of-process the engine runs in its own process (the renderer program),
/// sandboxed (Windows: the AppContainer; Linux: namespaces, seccomp filter and Landlock) unless --no-sandbox turns it off (to
/// debug the renderer); --script-engine il runs the pages on the own JavaScript engine (Script.IL, #1473), jint (the default) on Jint.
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
