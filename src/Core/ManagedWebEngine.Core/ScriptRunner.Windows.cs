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
                return null;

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

    /// <summary>Another window as this runner's realm sees it.</summary>
    private sealed class ScriptWindow(ScriptRunner runner, WindowHandle handle) : IScriptWindow
    {
        public bool Closed => handle.Closed;

        public string Name => handle.Name;

        public IScriptWindow? Opener => runner.Wrap(handle.Opener);

        public void Close() => handle.Close();

        public void Navigate(string url) => handle.Navigate(url);

        public void PostMessage(StructuredData data, string targetOrigin) =>
            handle.PostMessage(data, targetOrigin, runner._document.Origin.Serialize(), runner.OwnHandle);
    }
}
