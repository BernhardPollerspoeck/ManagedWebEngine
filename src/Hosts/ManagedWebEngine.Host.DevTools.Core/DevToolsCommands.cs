namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The inspector's keyboard commands by name, so every view binds the same keys: <see cref="ForKey"/> maps a key to its command
/// and <see cref="DevToolsInspector.Execute"/> runs it.
/// </summary>
public static class DevToolsCommands
{
    /// <summary>F8: resumes a paused page, pauses a running one.</summary>
    public const string ResumeOrPause = "Debugger.ResumeOrPause";

    /// <summary>F10 while paused.</summary>
    public const string StepOver = "Debugger.StepOver";

    /// <summary>F11 while paused.</summary>
    public const string StepInto = "Debugger.StepInto";

    /// <summary>Shift+F11 while paused.</summary>
    public const string StepOut = "Debugger.StepOut";

    /// <summary>Switches the "Select element" mode on or off (the views' toggle button; no key of its own).</summary>
    public const string ToggleSelectElement = "Elements.ToggleSelectElement";

    /// <summary>The command of a key ("F8", "F10", "F11") with or without Shift, null for any other key.</summary>
    public static string? ForKey(string key, bool shift) => key switch
    {
        "F8" => ResumeOrPause,
        "F10" => StepOver,
        "F11" => shift ? StepOut : StepInto,
        _ => null,
    };
}
