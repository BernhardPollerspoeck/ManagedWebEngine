using Avalonia;
using Avalonia.Threading;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo window: <c>ManagedWebEngine.Host.Demo [--out-of-process [--no-sandbox]] [url-or-file]</c>; without a URL the built-in
/// start page opens, with --out-of-process the engine runs in its own process (the renderer program), sandboxed (Windows: the
/// AppContainer; Linux: namespaces, seccomp filter and Landlock) unless --no-sandbox turns it off (to debug the renderer).
/// </summary>
internal static class Program
{
    /// <summary>The built-in start page next to the program.</summary>
    public static string StartPageUrl => new Uri(Path.Combine(AppContext.BaseDirectory, "StartPage.html")).AbsoluteUri;

    [STAThread]
    public static int Main(string[] args)
    {
        // --script-engine il: the pages run on the own JavaScript engine (#1473); Jint stays the default.
        var engineOption = Array.IndexOf(args, "--script-engine");
        DemoEngine.OwnScriptEngine = engineOption >= 0 && engineOption + 1 < args.Length && args[engineOption + 1] == "il";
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
