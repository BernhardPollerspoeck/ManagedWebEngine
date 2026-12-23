using System.Windows;
using ManagedWebEngine.Host.Demo;

namespace ManagedWebEngine.Host.Wpf.Demo;

/// <summary>
/// The WPF sample window: <c>ManagedWebEngine.Host.Wpf.Demo [--in-process | --no-sandbox] [url-or-file]</c>; without a URL the
/// built-in start page opens. As in the Avalonia demo (#1488) the engine runs in renderer processes, sandboxed and with a memory
/// limit per renderer, unless --in-process keeps it in this process; the Avalonia demo's composition root builds it (DemoEngine.cs, linked).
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

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            DemoLog.Error("Unhandled exception on the UI thread.", e.Exception);
            e.Handled = true;
        };

        var connection = DemoEngine.StartForWindow(args.Contains("--in-process"), !args.Contains("--no-sandbox"), out var startError);
        var startUrl = args.FirstOrDefault(a => a.Length > 0 && a is not ("--in-process" or "--out-of-process" or "--no-sandbox")) ?? StartPageUrl;
        var window = new MainWindow(connection, startUrl);
        if (startError is not null)
        {
            window.ShowError(startError);
        }

        app.Exit += (_, _) => connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        return app.Run(window);
    }
}
