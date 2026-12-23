using System.Windows.Forms;
using ManagedWebEngine.Host.Demo;

namespace ManagedWebEngine.Host.WinForms.Demo;

/// <summary>
/// The WinForms sample window: <c>ManagedWebEngine.Host.WinForms.Demo [--in-process | --no-sandbox] [url-or-file]</c>;
/// without a URL the built-in start page opens. The engine runs in renderer processes (#1488), sandboxed (AppContainer on
/// Windows, namespaces, seccomp filter and Landlock on Linux) unless --no-sandbox turns it off, and with a memory limit per
/// renderer; with --in-process it runs in this process. The engine is the Avalonia demo's (DemoEngine.cs).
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
        Application.ThreadException += (_, e) => DemoLog.Error("Unhandled exception on the UI thread.", e.Exception);
        ApplicationConfiguration.Initialize();

        var connection = DemoEngine.StartForWindow(args.Contains("--in-process"), !args.Contains("--no-sandbox"), out var startError);

        var startUrl = args.FirstOrDefault(a => a.Length > 0 && a is not ("--in-process" or "--out-of-process" or "--no-sandbox")) ?? StartPageUrl;
        using var form = new MainForm(connection, startUrl);
        if (startError is not null)
        {
            form.ShowError(startError);
        }

        Application.Run(form);
        connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        return 0;
    }
}
