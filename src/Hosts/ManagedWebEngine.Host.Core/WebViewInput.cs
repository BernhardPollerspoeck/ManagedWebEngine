namespace ManagedWebEngine.Host;

/// <summary>
/// A mouse or pen event of the view, mapped by the wrapper from its framework's event. X and Y are in the view's own
/// coordinates (device-independent pixels from the page area's top-left corner); the core turns them into device pixels.
/// </summary>
public readonly record struct WebViewPointerInput(PointerAction Action, double X, double Y, MouseButton Button, MouseButtons Buttons,
    Modifiers Modifiers, long TimestampMs);

/// <summary>
/// A wheel or touchpad scroll of the view at X, Y (as <see cref="WebViewPointerInput"/>). The deltas follow the DOM: positive
/// DeltaY scrolls down (most frameworks report the opposite sign, the wrapper flips it). Smooth (#1459): a wheel click the
/// engine animates in a short ease-out; false for deltas that apply at once (a touchpad's precise ones).
/// </summary>
public readonly record struct WebViewWheelInput(double X, double Y, double DeltaX, double DeltaY, WheelDeltaMode Mode, Modifiers Modifiers,
    long TimestampMs, bool Smooth = false);

/// <summary>
/// A key of the view with DOM KeyboardEvent names (key, code), mapped by the wrapper from its framework's key enum. Typed
/// characters come as text (<see cref="WebViewCore.SendText"/>), not as keys.
/// </summary>
public readonly record struct WebViewKeyInput(KeyAction Action, string Key, string Code, Modifiers Modifiers, bool Repeat = false,
    long TimestampMs = 0);
