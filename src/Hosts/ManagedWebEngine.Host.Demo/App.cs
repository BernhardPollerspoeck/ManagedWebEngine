using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace ManagedWebEngine.Host.Demo;

internal sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // ManagedWebEngine.Host.Demo [--out-of-process [--no-sandbox]] [url-or-file]
            var args = desktop.Args ?? [];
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

            // The engine-wide mask list every web view of the demo shares, kept in the app-data folder (#1275).
            DemoEngine.KeepUserAgentMasks(UserAgentMaskList.Default, DemoEngine.UserAgentMasksFile);
            var startUrl = args.FirstOrDefault(a => a.Length > 0 && a is not ("--out-of-process" or "--no-sandbox")) ?? Program.StartPageUrl;
            var window = new MainWindow(connection, startUrl);
            if (startError is not null)
            {
                window.ShowStartError(startError);
            }

            // The session type and the render scaling go to the log once the window is shown and knows its screen (#1461).
            window.Opened += (_, _) => DemoLog.Session(window.RenderScaling);
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
