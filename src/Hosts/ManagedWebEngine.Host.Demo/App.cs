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
            // ManagedWebEngine.Host.Demo [--out-of-process [--no-sandbox]] [--script-engine il|jint] [--fake-capture-devices] [url-or-file]
            var (outOfProcess, sandbox, ownScriptEngine, fakeCaptureDevices, startUrl) = ParseArguments(desktop.Args ?? []);
            DemoEngine.OwnScriptEngine = ownScriptEngine;
            DemoEngine.FakeCaptureDevices = fakeCaptureDevices;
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
            var window = new MainWindow(connection, startUrl ?? Program.StartPageUrl);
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

    /// <summary>
    /// The demo's arguments: --out-of-process, --no-sandbox, --script-engine il|jint (#1473: il runs the pages on the own
    /// JavaScript engine; Jint stays the default), --fake-capture-devices (#1505: the media process's test camera and
    /// microphone) and the start address, the first other non-empty argument (null: the start page).
    /// </summary>
    internal static (bool OutOfProcess, bool Sandbox, bool OwnScriptEngine, bool FakeCaptureDevices, string? StartUrl) ParseArguments(
        IReadOnlyList<string> args)
    {
        bool outOfProcess = false, sandbox = true, ownScriptEngine = false, fakeCaptureDevices = false;
        string? startUrl = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--out-of-process":
                    outOfProcess = true;
                    break;
                case "--no-sandbox":
                    sandbox = false;
                    break;
                case "--fake-capture-devices":
                    fakeCaptureDevices = true;
                    break;
                case "--script-engine":
                    // Its value is the next argument; anything but il (jint, an unknown value, none) keeps Jint.
                    ownScriptEngine = i + 1 < args.Count && args[++i] == "il";
                    break;
                case { Length: > 0 } address when startUrl is null:
                    startUrl = address;
                    break;
            }
        }

        return (outOfProcess, sandbox, ownScriptEngine, fakeCaptureDevices, startUrl);
    }
}
