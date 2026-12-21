using System.Windows.Forms;
using ManagedWebEngine.Host.Demo;

namespace ManagedWebEngine.Host.WinForms.Demo;

/// <summary>
/// The WinForms sample window: <c>ManagedWebEngine.Host.WinForms.Demo [--out-of-process [--no-sandbox]] [url-or-file]</c>;
/// without a URL the built-in start page opens, with --out-of-process the engine runs in its own process (the renderer
/// program), sandboxed (AppContainer on Windows, namespaces, seccomp filter and Landlock on Linux) unless --no-sandbox turns it off. The engine is the Avalonia demo's (DemoEngine.cs).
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

        var outOfProcess = args.Contains("--out-of-process");
        var sandbox = !args.Contains("--no-sandbox");
        string? startError = null;
        IEngineConnection connection;
        try
        {
            connection = outOfProcess ? DemoEngine.StartOutOfProcess(sandbox) : DemoEngine.Start();
        }
        catch (IOException exception) when (outOfProcess)
        {
            // The window still opens: the engine runs in this process, and the red bar says why.
            DemoLog.Error("The renderer process did not start.", exception);
            startError = $"The renderer process did not start ({exception.Message}); the engine runs in this process. Details in {DemoLog.FilePath}";
            connection = DemoEngine.Start();
        }

        var startUrl = args.FirstOrDefault(a => a.Length > 0 && a is not ("--out-of-process" or "--no-sandbox")) ?? StartPageUrl;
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
