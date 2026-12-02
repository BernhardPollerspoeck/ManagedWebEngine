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
            // ManagedWebEngine.Host.Demo [--out-of-process] [url-or-file]
            var args = desktop.Args ?? [];
            var outOfProcess = args.Contains("--out-of-process");
            var connection = outOfProcess ? DemoEngine.StartOutOfProcess() : DemoEngine.Start();
            var startUrl = args.FirstOrDefault(a => a.Length > 0 && a != "--out-of-process") ?? Program.StartPageUrl;
            desktop.MainWindow = new MainWindow(connection, startUrl);
            desktop.Exit += (_, _) => connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
