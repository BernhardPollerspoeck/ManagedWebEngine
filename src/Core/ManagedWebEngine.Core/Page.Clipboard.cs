using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;

namespace ManagedWebEngine.Core;

/// <summary>
/// The clipboard events (Clipboard API 5, #1423): Ctrl+C and Ctrl+X fire a cancelable <c>copy</c> or <c>cut</c> with a
/// writable clipboardData at the focused text field or editing host, else at the element where the selection starts, else
/// at the body. Not canceled, the selection goes to the host as text and HTML (and a cut deletes it); canceled, what the
/// listeners set with setData goes instead (nothing when they set nothing) and a cut deletes nothing. A paste from the host
/// fires <c>paste</c> with a read-only clipboardData holding its text, HTML and files; not canceled, a text field takes the
/// text, an editing host the HTML through <see cref="PasteSanitizer"/> (the text without HTML or in a plaintext-only host).
/// After its dispatch an event's clipboardData is protected. <c>navigator.clipboard.read</c> asks the host
/// (<see cref="ClipboardReadRequested"/>) and waits for its answer.
/// </summary>
internal sealed partial class Page
{
    // The inline elements whose formatting a copied selection inside them keeps (the clipboard HTML wraps it in their clones).
    private static readonly HashSet<string> FormattingElements =
    [
        "a", "abbr", "b", "big", "cite", "code", "del", "dfn", "em", "font", "i", "ins", "kbd", "mark", "q", "s", "samp", "small", "span",
        "strike", "strong", "sub", "sup", "tt", "u", "var",
    ];

    private readonly Lock _clipboardLock = new();
    private readonly Dictionary<long, TaskCompletionSource<ClipboardReadAnswered>> _clipboardReads = [];
    private long _lastClipboardRead;

    /// <summary>
    /// Fires copy or cut at <paramref name="target"/>; then writes the listeners' data (canceled) or
    /// <paramref name="selection"/>'s text and HTML and runs <paramref name="cut"/> (not canceled).
    /// </summary>
    private void CopyOrCut(Element target, bool isCut, Func<(string Text, string Html)?> selection, Action? cut)
    {
        var data = new DataTransfer();
        var @event = new ClipboardEvent(isCut ? "cut" : "copy")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, ClipboardData = data,
        };
        var proceed = target.DispatchEvent(@event);
        var text = data.GetData("text/plain");
        var html = data.GetData("text/html");
        var written = data.Items.Count > 0;
        data.Mode = DataTransferMode.Protected;
        if (!proceed)
        {
            if (written)
            {
                Publish(new CopyToClipboard(_id, text, html));
            }

            return;
        }

        if (selection() is not { } selected || selected.Text.Length == 0 && selected.Html.Length == 0)
        {
            return;
        }

        Publish(new CopyToClipboard(_id, selected.Text, selected.Html));
        cut?.Invoke();
    }

    /// <summary>The target of a clipboard event in <paramref name="context"/> without a focused editable element.</summary>
    private static Element? ClipboardTarget(BrowsingContext context)
    {
        if (context.Document is not { } document)
        {
            return null;
        }

        if (document.SelectionIfCreated?.Range is { } range)
        {
            var start = range.StartContainer;
            if ((start as Element ?? start.ParentElement) is { } element)
            {
                return element;
            }
        }

        return document.Body ?? document.DocumentElement;
    }

    /// <summary>
    /// The document's selection as an HTML fragment: its cloned contents, wrapped in clones of the inline formatting elements
    /// it lies in (so bold text copied from inside a b stays bold); empty for a collapsed or missing selection.
    /// </summary>
    private static string SelectionHtml(Document document)
    {
        if (document.SelectionIfCreated?.Range is not { Collapsed: false } range)
        {
            return string.Empty;
        }

        Node content = range.CloneContents();
        var ancestor = range.CommonAncestorContainer;
        for (var element = ancestor as Element ?? ancestor.ParentElement; element is not null && FormattingElements.Contains(element.LocalName);
             element = element.ParentElement)
        {
            var wrapper = (Element)element.CloneNode(deep: false);
            wrapper.RemoveAttribute("id");
            wrapper.AppendChild(content);
            content = wrapper;
        }

        return HtmlSerializer.Serialize(content);
    }

    /// <summary>
    /// Pasted text, HTML and files from the host's clipboard: the paste event, then (not canceled) the text into a text field
    /// or the HTML into an editing host.
    /// </summary>
    public void Paste(string text, string html, ClipboardFile[] files)
    {
        if (ToFocusedRemoteFrame(new PasteText(_id, text, html, files.Length > 0 ? files : null)))
        {
            return;
        }

        var context = _focusedContext ?? _top;
        var field = FocusedTextControl;
        var host = field is null ? FocusedEditingHost : null;
        if ((field ?? host ?? ClipboardTarget(context)) is not { } target)
        {
            return;
        }

        var data = new DataTransfer();
        if (text.Length > 0)
        {
            data.SetData("text/plain", text);
        }

        if (html.Length > 0)
        {
            data.SetData("text/html", html);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var file in files)
        {
            data.AddFile(new SelectedFile(file.Name, file.Type, now, file.Data));
        }

        data.Mode = DataTransferMode.ReadOnly;
        var proceed = target.DispatchEvent(new ClipboardEvent("paste")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, ClipboardData = data,
        });
        data.Mode = DataTransferMode.Protected;
        if (!proceed)
        {
            return;
        }

        if (field is not null)
        {
            Insert(text, "insertFromPaste");
        }
        else if (host is not null && FocusedEditingHost == host)
        {
            if (html.Length > 0 && !ContentEditable.IsPlaintextOnly(host))
            {
                PasteHtml(host, html);
            }
            else if (text.Length > 0)
            {
                EditingInsert(text, "insertFromPaste");
            }
        }
    }

    // The sanitized HTML into the editing host at its selection, as insertHTML inserts (beforeinput insertFromPaste first).
    private void PasteHtml(Element host, string html)
    {
        var target = HostSelection(host) ?? EnsureCaret(host);
        RunEditing(host, "insertFromPaste", null, target, () =>
            EditingCommands.Apply(host, "insertHTML", html, target.Start, target.End, lineFeed: false, ParsePasted) is var (caret, _)
                ? caret
                : null);
    }

    private DocumentFragment ParsePasted(string markup, Element context)
    {
        var document = context.NodeDocument;
        var fragment = document.CreateDocumentFragment();
        foreach (var node in Services.Html.ParseFragment(markup, context, new HtmlParseOptions(document.Url) { ScriptingEnabled = document.ScriptingEnabled }))
        {
            fragment.AppendChild(node);
        }

        PasteSanitizer.Sanitize(fragment);
        return fragment;
    }

    /// <summary>
    /// <c>navigator.clipboard.read</c> and <c>readText</c> of a document of <paramref name="origin"/>: asks the host and returns
    /// its answer (the engine thread is not blocked meanwhile).
    /// </summary>
    internal Task<ClipboardReadAnswered> RequestClipboardReadAsync(string origin)
    {
        var answer = new TaskCompletionSource<ClipboardReadAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_clipboardLock)
        {
            id = ++_lastClipboardRead;
            _clipboardReads[id] = answer;
        }

        Publish(new ClipboardReadRequested(_id, id, origin));
        return answer.Task;
    }

    /// <summary>The host's answer to a clipboard read; an answer to an unknown request is dropped.</summary>
    public void AnswerClipboardRead(ClipboardReadAnswered answer)
    {
        TaskCompletionSource<ClipboardReadAnswered>? waiting;
        lock (_clipboardLock)
        {
            if (!_clipboardReads.Remove(answer.RequestId, out waiting))
            {
                return;
            }
        }

        waiting.TrySetResult(answer);
    }

    /// <summary><c>navigator.clipboard.write</c> and <c>writeText</c>: the text and HTML to the host's clipboard.</summary>
    internal void WriteClipboard(string text, string html) => Publish(new CopyToClipboard(_id, text, html));
}
