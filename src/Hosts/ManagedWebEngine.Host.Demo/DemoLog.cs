namespace ManagedWebEngine.Host.Demo;

/// <summary>Writes errors to stderr and to mwe-demo.log in the user's local application data folder.</summary>
internal static class DemoLog
{
    private static readonly Lock Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "mwe-demo.log");

    public static void Error(string message, Exception? exception = null)
    {
        var line = $"{DateTimeOffset.Now:O} {message}{(exception is null ? "" : Environment.NewLine + exception)}";
        Console.Error.WriteLine(line);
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
