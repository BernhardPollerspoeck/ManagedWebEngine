using Avalonia;
using Avalonia.Input.TextInput;
using Avalonia.Threading;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The page surface's client of Avalonia's text input method (#1384): the IME's preedit text goes to the page as the
/// composition (shown underlined in the focused text field), its committed text (Avalonia's TextInput while composing)
/// commits it, and a preedit that ends without committed text cancels it. The cursor rectangle is the caret of the page's
/// focused text field, so the IME's candidate window opens at it (Windows IMM, IBus and Fcitx on Linux).
/// </summary>
internal sealed class PageTextInputClient : TextInputMethodClient
{
    private readonly PageSurface _surface;
    private readonly WebViewCore _core;
    private bool _composing;
    private bool _endPending;

    public PageTextInputClient(PageSurface surface, WebViewCore core)
    {
        _surface = surface;
        _core = core;
        core.TextInputCaretChanged += (_, _) => RaiseCursorRectangleChanged();
    }

    /// <summary>True while a composition the IME started has not been committed or canceled.</summary>
    public bool Composing => _composing;

    public override Visual TextViewVisual => _surface;

    public override bool SupportsPreedit => true;

    public override bool SupportsSurroundingText => false;

    public override string SurroundingText => string.Empty;

    public override Rect CursorRectangle => _core.TextInputCaret is { } caret
        ? new Rect(caret.X, caret.Y, Math.Max(1, caret.Width), Math.Max(1, caret.Height))
        : default;

    public override TextSelection Selection { get; set; }

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorPos)
    {
        if (!string.IsNullOrEmpty(preeditText))
        {
            _composing = true;
            _endPending = false;
            var caret = Math.Clamp(cursorPos ?? preeditText.Length, 0, preeditText.Length);
            _core.UpdateComposition(preeditText, caret, caret);
            return;
        }

        if (!_composing || _endPending)
        {
            return;
        }

        // The preedit ended: committed text, if any, comes as TextInput (on some platforms just after this); without it the
        // composition was canceled (Esc, or everything deleted).
        _endPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_composing && _endPending)
            {
                _composing = _endPending = false;
                _core.CancelComposition();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Committed text while composing: it ends the composition with it.</summary>
    public void Commit(string text)
    {
        _composing = _endPending = false;
        _core.CommitComposition(text);
    }
}
