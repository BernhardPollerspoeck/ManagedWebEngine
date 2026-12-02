# ManagedWebEngine.Host.Avalonia

An Avalonia control that shows a web page rendered by [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET.

`WebView` contains no engine: the host creates one and passes its `IEngineConnection` (from `ManagedWebEngine.Host.Abstractions`). The control shows the page's frames at the window's scale factor, a vertical scrollbar, and forwards pointer, wheel and scroll keys to the engine, as well as typed text (`TextInput`), Backspace, Delete and the Ctrl+A/C/X/V shortcuts for the page's text fields; on Ctrl+V it reads the window's clipboard and sends the text as `PasteText`.

```csharp
var view = new WebView { Connection = connection };   // set before the view is shown
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.ZoomFactor = 1.5;                                // 0.25 to 5
```

- Properties (Avalonia properties, bindable): `Source` (the current URL; setting it navigates), `Title`, `IsLoading`, `CanGoBack`, `CanGoForward`, `ZoomFactor`, `IsCrashed`.
- Methods: `Navigate(url)`, `GoBack()`, `GoForward()`, `Reload()`, `Stop()`. URLs are sent as they are: the host normalises typed addresses.
- Events: `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `TitleChanged`, `LinkClicked` (set `Handled` and the view does not navigate), `Error` (engine faults and failures while talking to the engine), `Crashed` (the page's renderer process died or stopped responding, `PageCrashed`), `EngineMessageReceived` (every engine message of the view's page, for other parts on the same page such as the inspector `DevToolsView` of `ManagedWebEngine.Host.Avalonia.DevTools`).
- With a renderer process per page (`RendererProcessManager` of `ManagedWebEngine.Ipc`), a crashed or hung page shows a crash page over the view with a Reload button; `Reload()` (or a navigation) starts a new renderer for the page and hides it.
- Zoom scales the device scale the view sends to the engine, so the viewport in CSS px shrinks or grows accordingly; the scroll position is kept proportionally.
- The view reads the connection's messages while it is in the visual tree, on the UI thread; one view per connection.

License: MIT.
