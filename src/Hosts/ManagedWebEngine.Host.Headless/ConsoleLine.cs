namespace ManagedWebEngine.Host.Headless;

/// <summary>A page console line as the headless host prints it (with <c>--console</c>).</summary>
internal static class ConsoleLine
{
    /// <summary>"[console.error] Uncaught TypeError: x is not a function (https://example.test/app.js:3)".</summary>
    public static string Format(ConsoleMessage message)
    {
        var level = message.Level.ToString().ToLowerInvariant();
        var position = message.Source.Length == 0 ? string.Empty : message.Line > 0 ? $" ({message.Source}:{message.Line})" : $" ({message.Source})";
        return $"[console.{level}] {message.Text}{position}";
    }

    /// <summary>
    /// A script dialog and the default the headless host answered it with (#1271):
    /// "[dialog.confirm] Delete it? (https://example.test) -> false".
    /// </summary>
    public static string Format(JavaScriptDialogRequested dialog)
    {
        var answer = dialog.Kind switch
        {
            JavaScriptDialogKind.Alert => "ok",
            JavaScriptDialogKind.Confirm => "false",
            JavaScriptDialogKind.Prompt => "null",
            _ => "leave",
        };
        return $"[dialog.{dialog.Kind.ToString().ToLowerInvariant()}] {dialog.Message} ({dialog.Origin}) -> {answer}";
    }
}
