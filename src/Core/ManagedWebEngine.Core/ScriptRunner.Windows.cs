using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The windows of a document's realm (#1270): <c>window.open</c>, <c>opener</c>, <c>name</c>, <c>close</c>, <c>closed</c>
/// and <c>postMessage</c> between the top-level windows of the engine (<see cref="Windows"/>). The realm sees each other
/// window as one <see cref="IScriptWindow"/> per window (<see cref="ScriptWindow"/>), so it can keep a WindowProxy's identity.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly Dictionary<WindowHandle, ScriptWindow> _windows = [];
    private (ScriptCallback Callback, SynchronizationContext? Context)? _windowListener;
    private FrameWindow? _frameWindow;
    private readonly Dictionary<BrowsingContext, ContextWindow> _contextWindows = [];

    /// <summary>The page's window, for a top-level document; null in a frame and in a worker.</summary>
    private WindowHandle? OwnHandle => _context is { IsTop: true } context ? context.Page.Window : null;

    IScriptWindow? IScriptHost.OpenWindow(string url, string target, string features)
    {
        if (_disposed || _context is not { } context)
        {
            return null;
        }

        var (parsed, noOpener) = Page.ParseFeatures(features);
        switch (target.Trim().ToLowerInvariant())
        {
            case "" or "_self":
            case "_top" when context.IsTop:
            case "_parent" when context.IsTop:
                ((IScriptHost)this).Navigate(url, false);
                return noOpener ? null : ((IScriptHost)this).OwnWindow;
            case "_top":
                context.Page.Publish(new NavigationRequested(context.Page.Id, url, false));
                return noOpener ? null : Wrap(context.Page.Window);
            case "_parent":
                var parent = context.Parent!;
                _ = NavigateParentLaterAsync();
                return noOpener ? null : ((IScriptHost)this).ParentWindow;

                async Task NavigateParentLaterAsync()
                {
                    await Task.Yield();
                    parent.Navigate(default, url, revalidate: false);
                }
        }

        return Wrap(context.Page.OpenWindow(url, target.Trim(), noOpener, parsed, _document.Url.Href));
    }

    // A frame's own window (the realm itself; frames have no WindowProxy of their parent, see contracts.md 9.79).
    IScriptWindow? IScriptHost.OwnWindow => OwnHandle is { } own ? Wrap(own) : _context is null ? null : _frameWindow ??= new FrameWindow(this);

    // The frame tree (#1287): every document has a realm of its own, so a frame sees its parent and the top-level window only as
    // restricted windows (name, closed, location, postMessage; no document), same-origin or not. A top-level document, and a frame
    // whose parent lives in another renderer (site isolation: it is the top of its own page there), gets its own window.
    IScriptWindow? IScriptHost.ParentWindow =>
        _context is not { } context ? null
        : context.Parent is not { } parent ? ((IScriptHost)this).OwnWindow
        : WindowOf(parent);

    IScriptWindow? IScriptHost.TopWindow =>
        _context is not { } context ? null
        : context.IsTop ? ((IScriptHost)this).OwnWindow
        : Wrap(context.Page.Window);

    int IScriptHost.FrameCount => FramesOf(_context).Count;

    // A frame's window (#1324): the same restricted window as a frame's parent, for every iframe of the document that has a frame,
    // same-origin or not. A frame in another renderer (site isolation) has no document here: its window takes no messages.
    // An iframe in a shadow tree (#1401) has its window here too, though it is not among window.frames.
    IScriptWindow? IScriptHost.ContentWindow(Element iframe) =>
        ConnectedFramesOf(_context).FirstOrDefault(child => child.Container == iframe) is { } frame ? WindowOf(frame) : null;

    IScriptWindow? IScriptHost.FrameAt(int index) =>
        FramesOf(_context) is var frames && index >= 0 && index < frames.Count ? WindowOf(frames[index]) : null;

    /// <summary>
    /// The frames of a context's document (window.frames, window.length): HTML's "document-tree child navigables", the nested
    /// contexts whose iframe is still in that document's tree; an iframe in a shadow tree is not one of them (#1401).
    /// </summary>
    private static List<BrowsingContext> FramesOf(BrowsingContext? context) =>
        context is { Document: { } document }
            ? [.. context.Children.Where(child => child.Container is { } iframe && iframe.GetRootNode() == document)]
            : [];

    /// <summary>
    /// The nested contexts of a context's document whose iframe is connected: in its tree or in a shadow tree of it (#1401).
    /// </summary>
    private static List<BrowsingContext> ConnectedFramesOf(BrowsingContext? context) =>
        context is { Document: { } document }
            ? [.. context.Children.Where(child => child.Container is { IsConnected: true } iframe && iframe.OwnerDocument == document)]
            : [];

    Element? IScriptHost.FrameElement =>
        _context is { Parent: { Document: { } parentDocument } parent, Container: { } container } && SameOrigin(parent, parentDocument)
            ? container
            : null;

    /// <summary>
    /// Whether this runner's document may reach the document of <paramref name="other"/>: the same origin, and neither of them in a
    /// sandboxed iframe without allow-same-origin (#1325), whose document has an opaque origin for this access.
    /// </summary>
    private bool SameOrigin(BrowsingContext other, Document otherDocument) =>
        _context is { SandboxedOrigin: false } && !other.SandboxedOrigin && otherDocument.Origin.IsSameOrigin(_document.Origin);

    IScriptWindow? IScriptHost.Opener => Wrap(OwnHandle?.Opener);

    void IScriptHost.DisownOpener()
    {
        if (OwnHandle is { } own)
        {
            own.Opener = null;
        }
    }

    string IScriptHost.WindowName
    {
        get => OwnHandle?.Name ?? _context?.Name ?? string.Empty;
        set
        {
            if (OwnHandle is { } own)
            {
                own.Name = value;
            }
            else if (_context is { } context)
            {
                context.Name = value;
            }
        }
    }

    void IScriptHost.ListenWindowMessages(ScriptCallback onMessage) => _windowListener = (onMessage, SynchronizationContext.Current);

    /// <summary>A message posted to this document's window: a task of its own on this runner's thread.</summary>
    internal void DeliverWindowMessage(StructuredData data, string sourceOrigin, IScriptWindow? source)
    {
        if (_windowListener is not { } listener)
        {
            return;
        }

        void Run()
        {
            if (!_disposed)
            {
                Deliver(listener.Callback, [data, sourceOrigin, source]);
            }
        }

        if (listener.Context is { } context)
        {
            context.Post(_ => Run(), null);
        }
        else
        {
            Run();
        }
    }

    internal IScriptWindow? Wrap(WindowHandle? handle)
    {
        if (handle is null)
        {
            return null;
        }

        if (!_windows.TryGetValue(handle, out var window))
        {
            _windows[handle] = window = new ScriptWindow(this, handle);
        }

        return window;
    }

    /// <summary>The window of a context of this runner's page as this runner's realm sees it: the page's window, or the frame's.</summary>
    internal IScriptWindow? WindowOf(BrowsingContext target) => target.IsTop ? Wrap(target.Page.Window) : ContextWindowOf(target);

    private IScriptWindow ContextWindowOf(BrowsingContext target)
    {
        if (!_contextWindows.TryGetValue(target, out var window))
        {
            _contextWindows[target] = window = new ContextWindow(this, target);
        }

        return window;
    }

    /// <summary>A frame's own window: <c>window.open(url, '_self')</c> and <c>postMessage</c> to itself.</summary>
    private sealed class FrameWindow(ScriptRunner runner) : IScriptWindow
    {
        public bool Closed => runner._disposed;

        public string Name => runner._context?.Name ?? string.Empty;

        public IScriptWindow? Opener => null;

        public void Close()
        {
            // A frame is no window a script may close.
        }

        public void Navigate(string url) => ((IScriptHost)runner).Navigate(url, false);

        public void PostMessage(StructuredData data, string targetOrigin)
        {
            var origin = runner._document.Origin.Serialize();
            if (targetOrigin == "*" || targetOrigin == origin)
            {
                runner.DeliverWindowMessage(data, origin, this);
            }
        }
    }

    /// <summary>
    /// A frame of this runner's page below the top-level window: <c>window.parent</c> of a frame two levels down, and
    /// <c>iframe.contentWindow</c> (#1324). Closed once the frame is gone: its iframe left the document, or the document around
    /// it was replaced.
    /// </summary>
    private sealed class ContextWindow(ScriptRunner runner, BrowsingContext target) : IScriptWindow
    {
        public bool Closed => runner._disposed || target.Parent is not { } parent || !ConnectedFramesOf(parent).Contains(target);

        public string Name => target.Name;

        public IScriptWindow? Opener => null;

        public IScriptWindow? Parent => target.Parent is { } parent ? runner.WindowOf(parent) : null;

        public IScriptWindow? Top => runner.Wrap(target.Page.Window);

        public int Length => FramesOf(target).Count;

        public bool SamePage => true;

        // The frame's realm while its document is of the runner's origin (#1325), asked on every access; created now for a
        // document without scripts of its own, as a tool's evaluation does.
        public IScriptRealm? SameOriginRealm =>
            !Closed && target.Document is { } document && runner.SameOrigin(target, document) ? target.EnsureScripts(fromScript: true)?.Realm : null;

        public void Close()
        {
            // A frame is no window a script may close.
        }

        public void Navigate(string url) => _ = NavigateLaterAsync(url);

        private async Task NavigateLaterAsync(string url)
        {
            await Task.Yield();
            target.Navigate(default, url, revalidate: false);
        }

        public void PostMessage(StructuredData data, string targetOrigin)
        {
            // A frame in another renderer (site isolation) has neither here: the message is dropped (no relay, contracts.md).
            if (!Closed && target.Scripts is { } scripts && target.Document is { } document)
            {
                var origin = document.Origin.Serialize();
                if (targetOrigin == "*" || targetOrigin == origin)
                {
                    // The receiver sees the sending frame as a window of its own frame tree (event.source).
                    scripts.DeliverWindowMessage(data, runner._document.Origin.Serialize(),
                        runner._context is { } sender ? scripts.WindowOf(sender) : null);
                }
            }
        }
    }

    /// <summary>Another window as this runner's realm sees it.</summary>
    private sealed class ScriptWindow(ScriptRunner runner, WindowHandle handle) : IScriptWindow
    {
        public bool Closed => handle.Closed;

        public string Name => handle.Name;

        public IScriptWindow? Opener => runner.Wrap(handle.Opener);

        // Only the frames of this runner's own page: another top-level window's frame tree belongs to its own engine thread.
        public int Length => handle.Page is { } page && page == runner._context?.Page ? FramesOf(page.Top).Count : 0;

        public bool SamePage => handle.Page is { } page && page == runner._context?.Page;

        // The top-level document's realm, for a frame of the same page and origin (#1325); created now if it has none yet.
        public IScriptRealm? SameOriginRealm =>
            SamePage && handle.Page!.Top is { Document: { } document } top && runner.SameOrigin(top, document) ? top.EnsureScripts(fromScript: true)?.Realm : null;

        public void Close() => handle.Close();

        public void Navigate(string url) => handle.Navigate(url);

        public void PostMessage(StructuredData data, string targetOrigin) =>
            handle.PostMessage(data, targetOrigin, runner._document.Origin.Serialize(), runner.OwnHandle,
                runner._context is { IsTop: false } frame ? frame : null);
    }
}
