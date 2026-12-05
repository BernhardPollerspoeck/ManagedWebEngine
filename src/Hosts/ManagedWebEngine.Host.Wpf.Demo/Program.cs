using System.Windows;
using ManagedWebEngine.Host.Demo;

namespace ManagedWebEngine.Host.Wpf.Demo;

/// <summary>
/// The WPF sample window: <c>ManagedWebEngine.Host.Wpf.Demo [url-or-file]</c>; without a URL the built-in start page opens. The
/// engine runs in this process, built by the Avalonia demo's composition root (DemoEngine.cs, linked).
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

        var connection = DemoEngine.Start();
        var startUrl = args.FirstOrDefault(a => a.Length > 0) ?? StartPageUrl;
        var window = new MainWindow(connection, startUrl);
        app.Exit += (_, _) => connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        return app.Run(window);
    }
}
