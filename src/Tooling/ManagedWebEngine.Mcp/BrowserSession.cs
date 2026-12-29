using System.Globalization;
using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ModelContextProtocol;

namespace ManagedWebEngine.Mcp;

/// <summary>
/// The one page of the MCP server and its history. Talks to the engine through the host messages only: a pump reads the
/// engine's messages, keeps a copy of the latest frame and acknowledges every frame at once. Every action waits for its
/// outcome (load state Complete and the frame after it, the scroll position, the answer to a request) or the timeout,
/// and reports failures as <see cref="McpException"/>, which the MCP server returns as tool errors.
/// </summary>
internal sealed class BrowserSession : IAsyncDisposable
{
    /// <summary>The viewport in CSS px; one CSS px is one device pixel.</summary>
    public const int ViewportWidth = 1024;

    public const int ViewportHeight = 768;

    private readonly IEngineConnection _connection;
    private readonly PageId _page = new(1);
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;
    // The history: every entry with the state its document gave it and the number of its document (entries a document added
    // with pushState or a fragment share it, so going between them is a popstate, not a load).
    private readonly List<HistoryEntry> _history = [];
    private int _historyIndex = -1;
    private int _lastDocument;
    private long _nextNavigation;
    private long _nextRequest;

    // Engine state, guarded by _lock; every change completes _changed.
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NavigationId _navigation;
    private bool _complete;
    private bool _settled;
    private string? _failure;

    // The download the current navigation turned out to be (#1272): named to the agent, never saved.
    private DownloadStarted? _download;
    private string? _fault;
    private string _title = string.Empty;
    private string _url = string.Empty;
    private int _status;
    private byte[]? _pixels;
    private int _frameWidth;
    private int _frameHeight;
    private int _frameStride;
    private long _frameId;
    private float _documentHeight;
    private float _scrollX;
    private float _scrollY;
    private long _scrollFrameId;
    private string? _clickedLink;
    private FormSubmitted? _submittedForm;
    private NavigationRequested? _requestedNavigation;
    private NewWindowRequested? _newWindow;

    // A click is waiting for the engine's answer: a new window it asks for is followed (FollowNewWindowAsync); any other
    // (a timer's window.open, a late one) is declined at once, so the page's window does not wait forever (#1270).
    private bool _inClick;
    private int? _requestedTraversal;
    private bool _historyLengthChanged;
    private PageText? _pageText;

    // The accessibility tree of the shown document by node id (the refs of read_tree), kept current by the engine's changes;
    // null before the first read_tree and after every navigation, when the refs become invalid.
    private Dictionary<int, AccessibilityNode>? _tree;
    private bool _treeRead;
    private long _treeRequest;
    private AccessibilityTree? _treeAnswer;
    private OptionsSelected? _selectAnswer;
    private FilePickerRequested? _filePicker;

    // The script dialog the page waits on (#1271): reported by the tool that caused it, answered with handle_dialog; every other
    // tool fails until then. The history before the running navigation comes back when the page kept its document.
    private JavaScriptDialogRequested? _dialog;
    private (HistoryEntry[] Entries, int Index)? _historyBeforeNavigation;

    public BrowserSession(IEngineConnection connection, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _timeout = timeout;
        _pump = Task.Run(PumpAsync);
        _connection.SendAsync(new CreatePage(_page, ViewportWidth, ViewportHeight, 1)).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Opens <paramref name="url"/> (a URL or the path of a local file) as a new history entry.</summary>
    public Task<string> NavigateAsync(string url, CancellationToken cancellationToken) =>
        Serialized(() => NavigateCoreAsync(ToUrl(url), addToHistory: true, cancellationToken), cancellationToken);

    public Task<string> BackAsync(CancellationToken cancellationToken) =>
        Serialized(() =>
        {
            if (_historyIndex <= 0)
            {
                throw new McpException("There is no previous page in the history.");
            }

            return GoCoreAsync(-1, cancellationToken);
        }, cancellationToken);

    public Task<string> ForwardAsync(CancellationToken cancellationToken) =>
        Serialized(() =>
        {
            if (_historyIndex >= _history.Count - 1)
            {
                throw new McpException("There is no next page in the history.");
            }

            return GoCoreAsync(1, cancellationToken);
        }, cancellationToken);

    public Task<string> ReloadAsync(CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            var navigation = StartNavigation();
            await _connection.SendAsync(new Reload(_page, navigation), cancellationToken);
            return await AwaitLoadAsync(_url, cancellationToken);
        }, cancellationToken);

    /// <summary>
    /// Answers the open script dialog (#1271): <paramref name="accept"/> is OK (or Leave for a beforeunload question), false
    /// Cancel (or Stay); <paramref name="text"/> is what an accepted prompt returns (without it its default text). The answer
    /// says what followed: the navigation a beforeunload let go, the next dialog, a navigation the script asked for.
    /// </summary>
    public Task<string> HandleDialogAsync(bool accept, string? text, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            JavaScriptDialogRequested dialog;
            lock (_lock)
            {
                dialog = _dialog ?? throw new McpException("No dialog is open.");
                _dialog = null;
            }

            await _connection.SendAsync(new JavaScriptDialogClosed(_page, dialog.RequestId, accept, accept ? text : null), cancellationToken);
            var answered = $"{(accept ? "Accepted" : "Dismissed")} the {DescribeDialog(dialog)}.";
            if (dialog.Kind == JavaScriptDialogKind.BeforeUnload)
            {
                if (accept)
                {
                    return $"{answered} {await AwaitLoadAsync(_url, cancellationToken)}";
                }

                await WaitOrThrowAsync(() => _failure is not null, "the page to stay", cancellationToken);
                lock (_lock)
                {
                    if (_historyBeforeNavigation is { } saved)
                    {
                        _history.Clear();
                        _history.AddRange(saved.Entries);
                        _historyIndex = saved.Index;
                    }

                    _failure = null;
                    _settled = true;
                }

                await SendHistoryLengthAsync(cancellationToken);
                return $"{answered} The page stayed: {_url}.";
            }

            // The page text is answered after the script went on (the engine answers in order).
            await RequestPageTextAsync(cancellationToken);
            return await FollowScriptNavigationAsync(cancellationToken) is { } navigated ? $"{answered} {navigated}" : answered;
        }, cancellationToken, dialogTool: true);

    /// <summary>The viewport, or with <paramref name="fullPage"/> the whole document (at most 16384 px tall), as PNG.</summary>
    public Task<byte[]> ScreenshotAsync(bool fullPage, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            int target;
            lock (_lock)
            {
                target = Math.Min(HeadlessRenderer.MaxFullPageHeight, (int)MathF.Ceiling(_documentHeight));
            }

            if (!fullPage || target <= ViewportHeight)
            {
                return EncodeFrame();
            }

            float scrollX, scrollY;
            lock (_lock)
            {
                (scrollX, scrollY) = (_scrollX, _scrollY);
            }

            await _connection.SendAsync(new Resize(_page, ViewportWidth, target, 1), cancellationToken);
            await WaitOrThrowAsync(() => _frameHeight == target, "the full-page frame", cancellationToken);
            var png = EncodeFrame();
            await _connection.SendAsync(new Resize(_page, ViewportWidth, ViewportHeight, 1), cancellationToken);
            await _connection.SendAsync(new ScrollTo(_page, scrollX, scrollY), cancellationToken);
            await WaitOrThrowAsync(() => _frameHeight == ViewportHeight, "the viewport frame after the full-page screenshot",
                cancellationToken);
            return png;
        }, cancellationToken);

    /// <summary>Title, URL, the text with "[n]" link markers, and the list of links with their targets.</summary>
    public Task<string> ReadPageAsync(CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            var text = await RequestPageTextAsync(cancellationToken);
            var result = new StringBuilder();
            result.Append("Title: ").AppendLine(text.Title);
            result.Append("URL: ").AppendLine(text.Url);
            result.AppendLine(Position());
            result.AppendLine();
            result.AppendLine(text.Text);
            if (text.Links.Length > 0)
            {
                result.AppendLine();
                result.AppendLine("Links:");
                foreach (var link in text.Links)
                {
                    result.Append(CultureInfo.InvariantCulture, $"[{link.Index}] {link.Text} -> {link.Href}").AppendLine();
                }
            }

            return result.ToString().TrimEnd();
        }, cancellationToken);

    /// <summary>
    /// Title, URL, scroll position and the accessibility tree as text, one node per line indented by depth:
    /// <c>[ref] role "name" level=n value="..." states</c>. Nodes deeper than <paramref name="maxDepth"/> (the document is
    /// depth 0) are left out; a text node that only repeats its parent's name is too. The refs stay valid until the next
    /// navigation.
    /// </summary>
    public Task<string> ReadTreeAsync(int? maxDepth, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            if (maxDepth < 0)
            {
                throw new McpException("max_depth must be 0 or more.");
            }

            var nodes = await RequestTreeAsync(cancellationToken);
            var result = new StringBuilder();
            lock (_lock)
            {
                result.Append("Title: ").AppendLine(_title);
                result.Append("URL: ").AppendLine(_url);
                result.AppendLine(PositionLocked());
            }

            result.AppendLine();
            var byId = nodes.ToDictionary(node => node.Id);
            var depths = new Dictionary<int, int>();
            var childCounts = nodes.CountBy(node => node.Parent).ToDictionary();
            var cut = false;
            foreach (var node in nodes)
            {
                var depth = byId.ContainsKey(node.Parent) ? depths[node.Parent] + 1 : 0;
                depths[node.Id] = depth;
                if (depth > maxDepth)
                {
                    cut = true;
                    continue;
                }

                if (node.Role == "text" && byId.TryGetValue(node.Parent, out var parent) && parent.Name == node.Name
                    && childCounts[node.Parent] == 1)
                {
                    continue;
                }

                result.Append(' ', depth * 2).AppendLine(Describe(node));
            }

            if (cut)
            {
                result.AppendLine();
                result.Append(CultureInfo.InvariantCulture, $"Nodes deeper than max_depth {maxDepth} are not shown.").AppendLine();
            }

            return result.ToString().TrimEnd();
        }, cancellationToken);

    /// <summary>
    /// Clicks link <paramref name="link"/> of <see cref="ReadPageAsync"/> (scrolled into view first), the node
    /// <paramref name="nodeRef"/> of <see cref="ReadTreeAsync"/> (its default action) or the point <paramref name="x"/>,
    /// <paramref name="y"/> of the viewport in CSS px. A click on a link opens it as a new history entry: the engine reports
    /// the link, the session navigates.
    /// </summary>
    public Task<string> ClickAsync(int? link, int? nodeRef, float? x, float? y, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            if ((link is null ? 0 : 1) + (nodeRef is null ? 0 : 1) + (x is null && y is null ? 0 : 1) > 1)
            {
                throw new McpException("Give only one of link, ref, or x and y.");
            }

            if (nodeRef is { } id)
            {
                var node = RequireNode(id);
                lock (_lock)
                {
                    _clickedLink = null;
                    _newWindow = null;
                    _inClick = true;
                }

                string? target;
                try
                {
                    await _connection.SendAsync(new PerformAccessibilityAction(_page, id, AccessibilityAction.Click), cancellationToken);
                    // The engine handles messages in order, so LinkClicked, if any, comes before this answer.
                    await RequestPageTextAsync(cancellationToken);
                }
                finally
                {
                    lock (_lock)
                    {
                        _inClick = false;
                    }
                }

                lock (_lock)
                {
                    target = _clickedLink;
                }

                if (await FollowNewWindowAsync(cancellationToken) is { } openedByNode)
                {
                    return $"Clicked {Describe(node)}. {openedByNode}";
                }

                return target is null
                    ? $"Clicked {Describe(node)}: it is not a link, nothing was opened."
                    : $"Clicked {Describe(node)}. " + await NavigateCoreAsync(target, addToHistory: true, cancellationToken);
            }

            float pointX, pointY;
            if (link is { } index)
            {
                var text = await RequestPageTextAsync(cancellationToken);
                var target = text.Links.FirstOrDefault(l => l.Index == index);
                if (target.Href is null)
                {
                    throw new McpException($"There is no link [{index}] on this page; it has {text.Links.Length} links.");
                }

                var centerX = target.X + target.Width / 2;
                var centerY = target.Y + target.Height / 2;
                float scrollX, scrollY;
                lock (_lock)
                {
                    (scrollX, scrollY) = (_scrollX, _scrollY);
                }

                if (centerY < scrollY || centerY >= scrollY + ViewportHeight)
                {
                    await ScrollToAsync(centerY - ViewportHeight / 2f, cancellationToken);
                    lock (_lock)
                    {
                        scrollY = _scrollY;
                    }
                }

                (pointX, pointY) = (centerX - scrollX, centerY - scrollY);
            }
            else if (x is { } px && y is { } py)
            {
                if (px < 0 || py < 0 || px >= ViewportWidth || py >= ViewportHeight)
                {
                    throw new McpException($"The point ({px}, {py}) is outside the {ViewportWidth}x{ViewportHeight} viewport.");
                }

                (pointX, pointY) = (px, py);
            }
            else
            {
                throw new McpException("Give link (the number from read_page), ref (from read_tree) or both x and y.");
            }

            var clicked = await ClickPointAsync(pointX, pointY, cancellationToken);
            var where = string.Create(CultureInfo.InvariantCulture, $"({pointX:0.#}, {pointY:0.#})");
            FormSubmitted? form;
            lock (_lock)
            {
                form = _submittedForm;
            }

            if (clicked is null && await FollowNewWindowAsync(cancellationToken) is { } opened)
            {
                return $"Clicked at {where}. {opened}";
            }

            if (clicked is null && form is not null)
            {
                return $"Clicked at {where}: the form was submitted ({form.Method}). "
                    + await NavigateCoreAsync(form.Url, addToHistory: true, cancellationToken, form);
            }

            if (clicked is null && await FollowScriptNavigationAsync(cancellationToken) is { } followed)
            {
                return $"Clicked at {where}. {followed}";
            }

            if (clicked is null)
            {
                return link is { } missed
                    ? throw new McpException($"Link [{missed}] could not be clicked at {where}: something else is there.")
                    : $"Clicked at {where}: there is no link, nothing happened.";
            }

            return $"Clicked the link at {where}. " + await NavigateCoreAsync(clicked, addToHistory: true, cancellationToken);
        }, cancellationToken);

    /// <summary>Moves the focus to the node <paramref name="nodeRef"/> of <see cref="ReadTreeAsync"/>, as from the keyboard.</summary>
    public Task<string> FocusAsync(int nodeRef, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            var node = await FocusNodeAsync(nodeRef, cancellationToken);
            return $"Focused {Describe(node)}.";
        }, cancellationToken);

    /// <summary>
    /// Types <paramref name="text"/> into the text field <paramref name="nodeRef"/> of <see cref="ReadTreeAsync"/> (focused
    /// first), or without it into the focused text field; the text replaces the field's selection, as typed text does.
    /// </summary>
    public Task<string> TypeAsync(int? nodeRef, string text, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            ArgumentNullException.ThrowIfNull(text);
            AccessibilityNode field;
            if (nodeRef is { } id)
            {
                field = await FocusNodeAsync(id, cancellationToken);
            }
            else
            {
                var focused = (await RequestTreeAsync(cancellationToken)).Where(n => n.States.HasFlag(AccessibilityStates.Focused))
                    .ToArray();
                field = focused.Length > 0
                    ? focused[^1]
                    : throw new McpException("Nothing has the focus; give the ref of a text field from read_tree.");
            }

            bool isTextField;
            lock (_lock)
            {
                // An editing host (contenteditable, #1385) is a textbox with the Editable state.
                isTextField = field.Role is "textbox" or "searchbox" or "spinbutton" || field.States.HasFlag(AccessibilityStates.Editable)
                    || (field.Role == "combobox" && !_tree!.Values.Any(n => n.Parent == field.Id && n.Role == "option"));
            }

            if (!isTextField)
            {
                throw new McpException($"{Describe(field)} is not a text field.");
            }

            if (field.States.HasFlag(AccessibilityStates.Disabled))
            {
                throw new McpException($"{Describe(field)} is disabled.");
            }

            await _connection.SendAsync(new TextInput(_page, text), cancellationToken);
            var typed = (await RequestTreeAsync(cancellationToken)).FirstOrDefault(n => n.Id == field.Id);
            return typed.Id == 0
                ? $"Typed into {Describe(field)}; it is no longer on the page."
                : $"Typed into {Describe(typed)}.";
        }, cancellationToken);

    /// <summary>
    /// Chooses options of the select <paramref name="nodeRef"/> of <see cref="ReadTreeAsync"/> as a user does: each of
    /// <paramref name="values"/> is an option's value or else its label; a single select takes one, a multiple select exactly
    /// the options given. The answer shows the select with its options and their new selection.
    /// </summary>
    /// <summary>
    /// Chooses files for the file input <paramref name="nodeRef"/> (#1273): its default action asks for files, the session
    /// answers the engine's <see cref="FilePickerRequested"/> with <paramref name="paths"/> and waits for the frame that shows them.
    /// </summary>
    public Task<string> UploadAsync(int nodeRef, string[] paths, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            ArgumentNullException.ThrowIfNull(paths);
            var node = RequireNode(nodeRef);
            var files = paths.Select(Path.GetFullPath).ToArray();
            if (files.FirstOrDefault(file => !File.Exists(file)) is { } missing)
            {
                throw new McpException($"The file \"{missing}\" does not exist.");
            }

            long frame;
            lock (_lock)
            {
                _filePicker = null;
            }

            await _connection.SendAsync(new PerformAccessibilityAction(_page, nodeRef, AccessibilityAction.Click), cancellationToken);
            // The engine handles messages in order: a file input has asked for files before it answers this request.
            await RequestPageTextAsync(cancellationToken);
            FilePickerRequested? picker;
            lock (_lock)
            {
                picker = _filePicker;
                frame = _frameId;
            }

            if (picker is null)
            {
                throw new McpException($"{Describe(node)} is not an enabled file input.");
            }

            if (files.Length > 1 && !picker.Multiple)
            {
                await _connection.SendAsync(new FilesChosen(_page, picker.RequestId, []), cancellationToken);
                throw new McpException($"{Describe(node)} takes only one file.");
            }

            await _connection.SendAsync(new FilesChosen(_page, picker.RequestId, [.. files.Select(file => new ChosenFile(file))]),
                cancellationToken);
            if (files.Length == 0)
            {
                return $"Cancelled the file choice of {Describe(node)}.";
            }

            // The engine reads the files and shows their names: the next frame has them.
            await WaitOrThrowAsync(() => _frameId > frame, "the chosen files", cancellationToken);
            return $"Chose {string.Join(", ", files.Select(Path.GetFileName))} for {Describe(node)}.";
        }, cancellationToken);

    public Task<string> SelectOptionAsync(int nodeRef, string[] values, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            ArgumentNullException.ThrowIfNull(values);
            var node = RequireNode(nodeRef);
            if (node.Role is not ("combobox" or "listbox"))
            {
                throw new McpException($"{Describe(node)} is not a select.");
            }

            var request = Interlocked.Increment(ref _nextRequest);
            await _connection.SendAsync(new SelectOptions(_page, request, nodeRef, [.. values.Select(v => new OptionChoice(v))]),
                cancellationToken);
            await WaitOrThrowAsync(() => _selectAnswer?.RequestId == request, "the selection", cancellationToken);
            string? error;
            lock (_lock)
            {
                error = _selectAnswer!.Error;
            }

            if (error is not null)
            {
                throw new McpException($"{Describe(node)}: {error}");
            }

            var nodes = await RequestTreeAsync(cancellationToken);
            var select = nodes.FirstOrDefault(n => n.Id == nodeRef);
            if (select.Id == 0)
            {
                return $"Selected in {Describe(node)}; it is no longer on the page.";
            }

            // The options are nodes below the select (also below an optgroup).
            var parents = nodes.ToDictionary(n => n.Id, n => n.Parent);
            var result = new StringBuilder();
            result.Append("Selected in ").Append(Describe(select)).AppendLine(":");
            foreach (var option in nodes.Where(n => n.Role == "option" && IsBelow(n.Parent, nodeRef, parents)))
            {
                result.Append("  ").AppendLine(Describe(option));
            }

            return result.ToString().TrimEnd();
        }, cancellationToken);

    private static bool IsBelow(int id, int ancestor, Dictionary<int, int> parents)
    {
        while (id != 0)
        {
            if (id == ancestor)
            {
                return true;
            }

            id = parents.GetValueOrDefault(id);
        }

        return false;
    }

    /// <summary>Scrolls the viewport by <paramref name="dy"/> CSS px (positive is down), kept inside the document.</summary>
    public Task<string> ScrollAsync(float dy, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            float scrollY;
            lock (_lock)
            {
                scrollY = _scrollY;
            }

            await ScrollToAsync(scrollY + dy, cancellationToken);
            return Position();
        }, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _connection.DisposeAsync();
        try
        {
            await _pump;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
        _gate.Dispose();
    }

    /// <summary>
    /// One tool call at a time: the page has one state. While a script dialog is open only handle_dialog
    /// (<paramref name="dialogTool"/>) works; a dialog the call opened ends it with a text that names it.
    /// </summary>
    private async Task<T> Serialized<T>(Func<Task<T>> action, CancellationToken cancellationToken, bool dialogTool = false)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            lock (_lock)
            {
                if (!dialogTool && _dialog is { } open)
                {
                    throw new McpException($"The page waits for an answer to its {DescribeDialog(open)}. Answer it with handle_dialog first.");
                }
            }

            return await action();
        }
        catch (DialogOpenedException opened)
        {
            var report = $"The page opened a {DescribeDialog(opened.Dialog)} and waits for an answer: use handle_dialog(accept, text?).";
            return typeof(T) == typeof(string) ? (T)(object)report : throw new McpException(report);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string DescribeDialog(JavaScriptDialogRequested dialog) => dialog.Kind switch
    {
        JavaScriptDialogKind.BeforeUnload => $"beforeunload question (leave {dialog.Origin}?)",
        JavaScriptDialogKind.Prompt => $"prompt \"{dialog.Message}\" (default \"{dialog.DefaultText}\") from {dialog.Origin}",
        _ => $"{dialog.Kind.ToString().ToLowerInvariant()} \"{dialog.Message}\" from {dialog.Origin}",
    };

    /// <summary>A script dialog opened while a tool waited for the page.</summary>
    private sealed class DialogOpenedException(JavaScriptDialogRequested dialog) : Exception("The page opened a dialog.")
    {
        public JavaScriptDialogRequested Dialog { get; } = dialog;
    }

    /// <param name="form">A submitted form: the navigation carries its method, body and content type.</param>
    private async Task<string> NavigateCoreAsync(string url, bool addToHistory, CancellationToken cancellationToken,
        FormSubmitted? form = null)
    {
        lock (_lock)
        {
            _historyBeforeNavigation = ([.. _history], _historyIndex);
        }

        (List<HistoryEntry> Entries, int Index)? before = null;
        if (addToHistory)
        {
            lock (_lock)
            {
                before = ([.. _history], _historyIndex);
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add(new HistoryEntry(url, null, ++_lastDocument));
                _historyIndex = _history.Count - 1;
            }

            await SendHistoryLengthAsync(cancellationToken);
        }

        var navigation = StartNavigation();
        await _connection.SendAsync(new Navigate(_page, navigation, url, form?.Method, form?.Body, form?.ContentType), cancellationToken);
        var loaded = await AwaitLoadAsync(url, cancellationToken);
        if (loaded.StartsWith(DownloadAnswer, StringComparison.Ordinal) && before is { } previous)
        {
            // A download leaves the page and the history as they were.
            lock (_lock)
            {
                _history.Clear();
                _history.AddRange(previous.Entries);
                _historyIndex = previous.Index;
            }

            await SendHistoryLengthAsync(cancellationToken);
        }

        return loaded;
    }

    private const string DownloadAnswer = "The URL is a download";

    /// <summary>
    /// Moves <paramref name="delta"/> entries through the history: to an entry of the shown document with PopState (nothing
    /// loads), to any other by loading it.
    /// </summary>
    private async Task<string> GoCoreAsync(int delta, CancellationToken cancellationToken)
    {
        HistoryEntry target;
        bool sameDocument;
        lock (_lock)
        {
            sameDocument = _history[_historyIndex + delta].Document == _history[_historyIndex].Document;
            _historyIndex += delta;
            target = _history[_historyIndex];
            if (sameDocument)
            {
                _url = target.Url;
            }
        }

        if (!sameDocument)
        {
            return await NavigateCoreAsync(target.Url, addToHistory: false, cancellationToken);
        }

        await _connection.SendAsync(new PopState(_page, target.Url, target.State), cancellationToken);
        await RequestPageTextAsync(cancellationToken);
        return $"Went to {target.Url} in the same document (popstate).";
    }

    /// <summary>Tells the engine the history's length (history.length).</summary>
    private Task SendHistoryLengthAsync(CancellationToken cancellationToken)
    {
        int count;
        lock (_lock)
        {
            count = _history.Count;
        }

        return _connection.SendAsync(new SetHistoryLength(_page, count), cancellationToken).AsTask();
    }

    /// <summary>
    /// Follows what a script of the page asked for during an action: a navigation (location; with Replace the current entry
    /// is replaced) or a move through the history (history.back, forward, go). Null if it asked for nothing.
    /// </summary>
    private async Task<string?> FollowScriptNavigationAsync(CancellationToken cancellationToken)
    {
        NavigationRequested? requested;
        int? traversal;
        bool lengthChanged;
        lock (_lock)
        {
            (requested, traversal, lengthChanged) = (_requestedNavigation, _requestedTraversal, _historyLengthChanged);
            (_requestedNavigation, _requestedTraversal, _historyLengthChanged) = (null, null, false);
        }

        if (lengthChanged)
        {
            await SendHistoryLengthAsync(cancellationToken);
        }

        if (requested is not null)
        {
            if (!requested.Replace || _historyIndex < 0)
            {
                return "The page navigated. " + await NavigateCoreAsync(requested.Url, addToHistory: true, cancellationToken);
            }

            lock (_lock)
            {
                _history[_historyIndex] = new HistoryEntry(requested.Url, null, ++_lastDocument);
            }

            return "The page navigated. " + await NavigateCoreAsync(requested.Url, addToHistory: false, cancellationToken);
        }

        if (traversal is { } delta)
        {
            if (delta == 0)
            {
                return "The page reloaded. " + await NavigateCoreAsync(_history[_historyIndex].Url, addToHistory: false, cancellationToken);
            }

            if (_historyIndex + delta >= 0 && _historyIndex + delta < _history.Count)
            {
                return "The page moved through the history. " + await GoCoreAsync(delta, cancellationToken);
            }
        }

        return null;
    }

    private NavigationId StartNavigation()
    {
        lock (_lock)
        {
            // A navigation invalidates the refs of read_tree, even one that fails (the error page is a new document).
            _tree = null;
            _navigation = new NavigationId(++_nextNavigation);
            _complete = false;
            _settled = false;
            _failure = null;
            _download = null;
            return _navigation;
        }
    }

    /// <summary>Waits for load state Complete of the current navigation and the frame that shows it.</summary>
    private async Task<string> AwaitLoadAsync(string url, CancellationToken cancellationToken)
    {
        await WaitOrThrowAsync(() => _settled, $"{url} to load", cancellationToken);
        lock (_lock)
        {
            if (_download is { } download)
            {
                var size = download.TotalBytes is { } total ? $", {total} bytes" : string.Empty;
                return $"{DownloadAnswer}: the file \"{download.SuggestedFileName}\" ({download.MimeType}{size}). It was not saved; "
                    + $"the page stays on {_url}.";
            }

            if (_failure is { } failure)
            {
                throw new McpException($"Navigation to {url} failed: {failure} The engine's error page is shown.");
            }

            return $"Loaded {_url} (HTTP {_status}), title \"{_title}\". {PositionLocked()}";
        }
    }

    private async Task<PageText> RequestPageTextAsync(CancellationToken cancellationToken)
    {
        var request = Interlocked.Increment(ref _nextRequest);
        await _connection.SendAsync(new GetPageText(_page, request), cancellationToken);
        await WaitOrThrowAsync(() => _pageText?.RequestId == request, "the page text", cancellationToken);
        lock (_lock)
        {
            return _pageText!;
        }
    }

    /// <summary>The whole accessibility tree in tree order, fresh from the engine; it also becomes the tree the refs refer to.</summary>
    private async Task<AccessibilityNode[]> RequestTreeAsync(CancellationToken cancellationToken)
    {
        var request = Interlocked.Increment(ref _nextRequest);
        lock (_lock)
        {
            _treeRequest = request;
        }

        await _connection.SendAsync(new GetAccessibilityTree(_page, request), cancellationToken);
        await WaitOrThrowAsync(() => _treeAnswer?.RequestId == request, "the accessibility tree", cancellationToken);
        lock (_lock)
        {
            return _treeAnswer!.Nodes;
        }
    }

    /// <summary>The node of a ref of read_tree; a tool error if read_tree was not called since the last navigation or the node is gone.</summary>
    private AccessibilityNode RequireNode(int nodeRef)
    {
        lock (_lock)
        {
            if (_tree is null)
            {
                throw new McpException(_treeRead
                    ? $"Ref [{nodeRef}] is no longer valid: the page has navigated since read_tree. Call read_tree again."
                    : "There are no refs yet; call read_tree first.");
            }

            return _tree.TryGetValue(nodeRef, out var node)
                ? node
                : throw new McpException($"There is no node [{nodeRef}] on this page; call read_tree again.");
        }
    }

    /// <summary>Focuses a node of read_tree and returns it as it is with the focus; a tool error if it cannot take the focus.</summary>
    private async Task<AccessibilityNode> FocusNodeAsync(int nodeRef, CancellationToken cancellationToken)
    {
        var node = RequireNode(nodeRef);
        if (!node.States.HasFlag(AccessibilityStates.Focusable))
        {
            throw new McpException($"{Describe(node)} cannot take the focus.");
        }

        await _connection.SendAsync(new PerformAccessibilityAction(_page, nodeRef, AccessibilityAction.Focus), cancellationToken);
        var focused = (await RequestTreeAsync(cancellationToken)).FirstOrDefault(n => n.Id == nodeRef);
        return focused.States.HasFlag(AccessibilityStates.Focused)
            ? focused
            : throw new McpException($"{Describe(node)} did not take the focus.");
    }

    /// <summary>One node of read_tree: <c>[ref] role "name" level=n value="..." description="..." states</c>.</summary>
    private static string Describe(AccessibilityNode node)
    {
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"[{node.Id}] {node.Role}");
        if (node.Name.Length > 0)
        {
            line.Append(' ').Append(Quote(node.Name));
        }

        if (node.Level > 0)
        {
            line.Append(CultureInfo.InvariantCulture, $" level={node.Level}");
        }

        if (node.Value.Length > 0)
        {
            line.Append(" value=").Append(Quote(node.Value));
        }

        if (node.Description.Length > 0)
        {
            line.Append(" description=").Append(Quote(node.Description));
        }

        foreach (var state in Enum.GetValues<AccessibilityStates>())
        {
            if (state != AccessibilityStates.None && node.States.HasFlag(state))
            {
                line.Append(' ').Append(state.ToString().ToLowerInvariant());
            }
        }

        return line.ToString();
    }

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// A click that opened a new window (#1270, a target=_blank link, window.open): the session has one page, so the window is
    /// declined in the engine (the opener sees it closed) and the page itself goes to the window's URL as a new history entry.
    /// Null when the click opened none.
    /// </summary>
    private async Task<string?> FollowNewWindowAsync(CancellationToken cancellationToken)
    {
        NewWindowRequested? request;
        lock (_lock)
        {
            request = _newWindow;
            _newWindow = null;
        }

        if (request is null)
        {
            return null;
        }

        await _connection.SendAsync(new DeclineNewWindow(_page, request.RequestId), cancellationToken);
        var form = request.Method is { } method ? new FormSubmitted(_page, request.Url, method, request.Body, request.ContentType) : null;
        return "It opens a new window; this browser has one page, so the page went to the new window's address instead. "
            + await NavigateCoreAsync(request.Url, addToHistory: true, cancellationToken, form);
    }

    /// <summary>Move, press and release the left button; returns the link the engine reported, if any.</summary>
    private async Task<string?> ClickPointAsync(float x, float y, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _newWindow = null;
            _clickedLink = null;
            _submittedForm = null;
            _requestedNavigation = null;
            _requestedTraversal = null;
            _inClick = true;
        }

        try
        {
            return await PressAsync(x, y, cancellationToken);
        }
        finally
        {
            lock (_lock)
            {
                _inClick = false;
            }
        }
    }

    private async Task<string?> PressAsync(float x, float y, CancellationToken cancellationToken)
    {

        var time = Environment.TickCount64;
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Move, x, y, MouseButton.None, MouseButtons.None,
            Modifiers.None, time), cancellationToken);
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left,
            Modifiers.None, time), cancellationToken);
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None,
            Modifiers.None, time), cancellationToken);

        // The engine handles messages in order, so LinkClicked or FormSubmitted, if any, comes before this answer.
        await RequestPageTextAsync(cancellationToken);
        lock (_lock)
        {
            return _clickedLink;
        }
    }

    private async Task ScrollToAsync(float y, CancellationToken cancellationToken)
    {
        float target, x;
        lock (_lock)
        {
            target = Math.Clamp(y, 0, Math.Max(0, _documentHeight - ViewportHeight));
            x = _scrollX;
            if (Math.Abs(target - _scrollY) < 0.5f)
            {
                return;
            }
        }

        await _connection.SendAsync(new ScrollTo(_page, x, target), cancellationToken);
        await WaitOrThrowAsync(() => Math.Abs(_scrollY - target) < 0.5f && _frameId > _scrollFrameId, "the scroll", cancellationToken);
    }

    private byte[] EncodeFrame()
    {
        lock (_lock)
        {
            return PngEncoder.Encode(_pixels!, _frameWidth, _frameHeight, _frameStride);
        }
    }

    private void RequirePage()
    {
        lock (_lock)
        {
            if (_history.Count == 0 || _pixels is null)
            {
                throw new McpException("No page is open yet; call navigate first.");
            }
        }
    }

    private string Position()
    {
        lock (_lock)
        {
            return PositionLocked();
        }
    }

    private string PositionLocked() => string.Create(CultureInfo.InvariantCulture,
        $"Viewport {ViewportWidth}x{ViewportHeight} at scroll y {_scrollY:0.#} of document height {_documentHeight:0.#}.");

    /// <summary>Waits until <paramref name="condition"/> holds (read under the lock); a timeout or engine fault is a tool error.</summary>
    private async Task WaitOrThrowAsync(Func<bool> condition, string what, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_fault is { } fault)
                {
                    _fault = null;
                    throw new McpException($"The engine failed: {fault}");
                }

                if (_dialog is { } dialog)
                {
                    // The page waits for the dialog: nothing else happens until handle_dialog answers it.
                    throw new DialogOpenedException(dialog);
                }

                if (condition())
                {
                    return;
                }

                changed = _changed.Task;
            }

            try
            {
                await changed.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new McpException($"Timed out after {_timeout.TotalSeconds:0} s waiting for {what}.");
            }
        }
    }

    private async Task PumpAsync()
    {
        await foreach (var message in _connection.ReadMessagesAsync(_stop.Token))
        {
            bool decline;
            lock (_lock)
            {
                Apply(message);
                decline = message is NewWindowRequested request && _newWindow != request;
                var changed = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                changed.TrySetResult();
            }

            if (decline)
            {
                // A new window outside a click: this browser has one page and nobody follows it.
                var request = (NewWindowRequested)message;
                await _connection.SendAsync(new DeclineNewWindow(request.Page, request.RequestId), _stop.Token);
            }

            if (message is FrameReady frame)
            {
                await _connection.SendAsync(new FrameAck(_page, frame.FrameId), _stop.Token);
            }
        }
    }

    private void Apply(EngineMessage message)
    {
        switch (message)
        {
            case NavigationCommitted committed when committed.Navigation == _navigation:
                _url = committed.Url;
                _status = committed.HttpStatus;
                break;

            case DownloadStarted download:
                // The MCP server names a download and does not save it (#1272).
                _download = download;
                _ = _connection.SendAsync(new CancelDownload(_page, download.Download)).AsTask();
                break;

            case NavigationFailed { Error: NavigationError.Download } failed when failed.Navigation == _navigation:
                _settled = true;
                break;

            case NavigationFailed failed when failed.Navigation == _navigation:
                _url = failed.Url;
                _status = 0;
                _failure = $"{failed.Error}: {failed.Message}";
                break;

            case TitleChanged title:
                _title = title.Title;
                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _navigation:
                _complete = true;
                break;

            case FrameReady frame:
                var length = checked((int)frame.Buffer.ByteLength);
                if (_pixels?.Length != length)
                {
                    _pixels = new byte[length];
                }

                _connection.Frames.GetPixels(frame.Buffer).CopyTo(_pixels);
                (_frameWidth, _frameHeight, _frameStride, _frameId) = (frame.Width, frame.Height, frame.Buffer.Stride, frame.FrameId);
                // Complete goes out right before the frame that shows it.
                _settled |= _complete;
                break;

            case DocumentSizeChanged size:
                _documentHeight = size.Height;
                break;

            case ScrollPositionChanged scroll:
                (_scrollX, _scrollY, _scrollFrameId) = (scroll.X, scroll.Y, _frameId);
                break;

            case LinkClicked clicked:
                _clickedLink = clicked.Url;
                break;

            case FormSubmitted form:
                _submittedForm = form;
                break;

            case NewWindowRequested request when _inClick && _newWindow is null:
                _newWindow = request;
                break;

            case NavigationRequested requested:
                _requestedNavigation = requested;
                break;

            case HistoryTraversalRequested traversal:
                _requestedTraversal = traversal.Delta;
                break;

            case HistoryEntryChanged entry when _historyIndex >= 0:
                // pushState, replaceState or a fragment navigation: the history follows, nothing loads.
                var document = _history[_historyIndex].Document;
                if (!entry.Replace)
                {
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                    _history.Add(new HistoryEntry(entry.Url, entry.State, document));
                    _historyIndex = _history.Count - 1;
                    _historyLengthChanged = true;
                }
                else
                {
                    _history[_historyIndex] = new HistoryEntry(entry.Url, entry.State, document);
                }

                _url = entry.Url;
                break;

            case PageText text:
                _pageText = text;
                break;

            case AccessibilityTree tree when tree.RequestId == _treeRequest:
                _treeAnswer = tree;
                _tree = tree.Nodes.ToDictionary(node => node.Id);
                _treeRead = true;
                break;

            case OptionsSelected selected:
                _selectAnswer = selected;
                break;

            case FilePickerRequested picker:
                _filePicker = picker;
                break;

            case AccessibilityTreeChanged changed when _tree is not null:
                foreach (var id in changed.Removed)
                {
                    _tree.Remove(id);
                }

                foreach (var node in changed.Changed)
                {
                    _tree[node.Id] = node;
                }

                break;

            case EngineFault fault:
                _fault = fault.Message;
                break;

            case JavaScriptDialogRequested dialog:
                _dialog = dialog;
                break;

            case PermissionRequested permission:
                // The agent has no permission tool (#1504): refused, prompt, so a page's query does not wait forever.
                _ = _connection.SendAsync(new PermissionAnswered(_page, permission.RequestId, Allowed: false)).AsTask();
                break;

            case DisplayCaptureRequested display:
                // Nor a screen to choose (#1515): no source, the page gets NotAllowedError.
                _ = _connection.SendAsync(new DisplayCaptureAnswered(_page, display.RequestId, null)).AsTask();
                break;

            case AuthenticationRequested login:
                // The agent has no login tool (#1299): cancelled, the server's 401 page is shown, so no navigation hangs.
                _ = _connection.SendAsync(new AuthenticationAnswered(_page, login.RequestId, Cancelled: true)).AsTask();
                break;

            case WebAuthnRequested webAuthn:
                // The agent has no authenticator (#1386): NotAllowedError, so no page waits.
                _ = _connection.SendAsync(new WebAuthnAnswered(_page, webAuthn.RequestId, "NotAllowedError",
                    "No authenticator is available.")).AsTask();
                break;
        }
    }

    // A path to an existing file becomes a file: URL; everything else is passed on as a URL (like the headless host).
    private static string ToUrl(string url) => File.Exists(url) ? new Uri(Path.GetFullPath(url)).AbsoluteUri : url;
}

/// <summary>An entry of the session's history: its URL, the state its document gave it (JSON, null for none) and the document's number.</summary>
internal sealed record HistoryEntry(string Url, string? State, int Document);
