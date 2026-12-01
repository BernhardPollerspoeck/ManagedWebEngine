using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Themes.Fluent;

namespace ManagedWebEngine.Host.Demo;

internal sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var connection = DemoEngine.Start();
            var startUrl = desktop.Args is [{ Length: > 0 } first, ..] ? first : Program.StartPageUrl;
            MainWindow? window = null;
            var model = new BrowserViewModel(connection, text => window?.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask);
            window = new MainWindow(model, startUrl);
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => connection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
