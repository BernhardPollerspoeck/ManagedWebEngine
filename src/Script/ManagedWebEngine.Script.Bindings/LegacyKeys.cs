namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The legacy key codes of KeyboardEvent (UI Events, appendix "Legacy key models"; #1475), shared by both engines: keyCode
/// and which of the common keys, and charCode of a keypress.
/// </summary>
public static class LegacyKeys
{
    /// <summary>The legacy keyCode (and which) of a key: letters and digits as their upper-case character code, 0 for unknown keys.</summary>
    public static int KeyCode(string key) => key switch
    {
        { Length: 1 } when char.IsAsciiLetterOrDigit(key[0]) => char.ToUpperInvariant(key[0]),
        " " => 32,
        "Enter" => 13,
        "Tab" => 9,
        "Backspace" => 8,
        "Escape" => 27,
        "Shift" => 16,
        "Control" => 17,
        "Alt" => 18,
        "PageUp" => 33,
        "PageDown" => 34,
        "End" => 35,
        "Home" => 36,
        "ArrowLeft" => 37,
        "ArrowUp" => 38,
        "ArrowRight" => 39,
        "ArrowDown" => 40,
        "Delete" => 46,
        "Process" => 229,
        _ => 0,
    };

    /// <summary>The legacy charCode: the character's code of a keypress with a one-character key, 0 otherwise.</summary>
    public static int CharCode(string type, string key) => type == "keypress" && key.Length == 1 ? key[0] : 0;
}
