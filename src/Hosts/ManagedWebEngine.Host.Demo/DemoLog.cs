namespace ManagedWebEngine.Host.Demo;

/// <summary>Writes errors and the pages' console lines to stderr and to mwe-demo.log in the user's local application data folder.</summary>
internal static class DemoLog
{
    private static readonly Lock Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "mwe-demo.log");

    public static void Error(string message, Exception? exception = null)
    {
        Write($"{DateTimeOffset.Now:O} {message}{(exception is null ? "" : Environment.NewLine + exception)}");
    }

    /// <summary>A console line of a page: "[console.warn] text (source:line)".</summary>
    public static void Console(ConsoleMessage message)
    {
        var level = message.Level.ToString().ToLowerInvariant();
        var position = message.Source.Length == 0 ? "" : message.Line > 0 ? $" ({message.Source}:{message.Line})" : $" ({message.Source})";
        Write($"{DateTimeOffset.Now:O} [console.{level}] {message.Text}{position}");
    }

    private static void Write(string line)
    {
        System.Console.Error.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
