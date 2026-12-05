# ManagedWebEngine.Host.Core

The framework-neutral web view core of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET. It holds all the logic of a web view, so any UI framework can show the engine with a thin wrapper: the Avalonia `WebView` (`ManagedWebEngine.Host.Avalonia`) is one, the raw Skia host (`ManagedWebEngine.Host.Skia`) draws it into an `SKCanvas`, and custom integrations (MAUI, Uno, games) build on the core directly. It references only `ManagedWebEngine.Host.Abstractions`, no UI framework.

`WebViewCore` contains no engine: the host creates one and passes its `IEngineConnection`.

```csharp
var core = new WebViewCore(uiContext);          // the wrapper's UI thread (null: the current context when reading starts)
core.Connection = connection;
core.Navigate("https://example.com/");          // waits for the page if it does not exist yet
core.StartReading();                            // when the view is shown; StopReading() when it goes
core.SetViewport(width, height, scale);         // page area in view units (DIPs) and device pixels per unit; the first creates the page
core.FrameReceived += (_, _) => CopyIntoMyBitmap(core.Frame!);   // BGRA8 premultiplied, Width x Height, Stride
core.StateChanged += (_, _) => UpdateMyProperties(core);         // Source, Title, IsLoading, CanGoBack, ..., the scrollbar's range
```

What the core does, and the wrapper does not:

- **Connection and page:** creates the page with the first viewport, resizes it, reads the engine's messages, copies every frame out of the engine's buffer into `Frame` and acknowledges it (`FrameAck`), so the engine draws the next one. A wrapper copies `Frame.Pixels` into its own bitmap on `FrameReceived`; the next frame of the same size reuses the array.
- **Navigation:** `Navigate`, `GoBack`, `GoForward`, `Reload`, `Stop`; the back/forward history with pushState entries (popstate without a load), `location` changes, submitted forms, the URL check's warning page ("Back to safety", "Continue anyway").
- **State:** `Source`, `Title`, `IsLoading`, `CanGoBack`, `CanGoForward`, `IsCrashed` with `CrashReason`, `CrashHeading`, `CrashDetails`, `ZoomFactor` (0.25 to 5, multiplies the device scale, keeps the scroll position proportionally), `Cursor`, `ScrollX`/`ScrollY`, `DocumentWidth`/`DocumentHeight`; `StateChanged`, `ScrollChanged`, `CursorChanged`.
- **Events:** `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `TitleChanged`, `LinkClicked` (set `Handled` and the core does not navigate), `UnsafeUrlContinueRequested` (set `Handled` and it does not go on), `Error`, `Crashed`, `ConsoleMessageReceived`, `EngineMessageReceived` (every message of the page, e.g. for the DevTools inspector), `CopyRequested` (put the text on the clipboard), `PasteRequested` (Ctrl+V: read the clipboard and call `Paste(text)`).
- **New windows (popups):** `NewWindowRequested` fires for `window.open` and for links and forms with `target=_blank` or a new target name; the engine has already blocked popups without a click or key press. To open one, create a new view (of any wrapper) and set `e.NewWindow` to its core before showing it: the core gives it a page of its own on the same connection (with its opener, so `window.opener` and `postMessage` work in process), navigates it and passes it its messages (a connection has one reader; the popup's core never reads itself). `e.Features` has the requested size and position. Leave `NewWindow` null and the request is declined, as blocked. `WindowCloseRequested` fires when the page's script calls `window.close()`: close the window and call `ClosePage()`.
- **Input:** neutral types the wrapper maps its framework's events onto: `SendPointer(WebViewPointerInput)`, `SendWheel(WebViewWheelInput)` (DOM sign: positive DeltaY scrolls down), `SendKey(WebViewKeyInput)` (DOM key names), `SendText(text)` (typed text and the committed result of an IME composition; the composition itself stays in the framework's IME, the host messages carry only committed text). Positions are in view units; the core sends device pixels.
- **Scrollbar:** `Scrollbar` holds the range in CSS px (`Value`, `Maximum`, `ViewportSize`, `LargeChange`, `SmallChange`). A native scrollbar control takes these values and calls `ScrollTo(y)`; a drawn one uses `ThumbBounds`, `HitTest`, `Press`, `Drag` and `Release` for a track of its own size.
- **Crash page:** after `PageCrashed` the core holds the crash state and the texts to show; the wrapper draws the page with a Reload button that calls `Reload()`.
- **Accessibility:** after `EnableAccessibility()` (when a screen reader reaches the view) the core asks the engine for the accessibility tree and keeps `Accessibility` (an `AccessibilityMirror`: nodes, children in order, the document node, the focused node) up to date; `Changed` says what changed. `NodeBounds(node)` gives a node's bounds scrolled and zoomed in view coordinates, `PerformAccessibilityAction` sends focus, click and scroll-into-view. The wrapper maps the mirror onto its automation API.
- **Threading:** the core raises every event on the synchronisation context it was given (the wrapper's UI thread); use it only on that thread.

New features of the web view (popups, dialogs, downloads, file upload, ...) appear on `WebViewCore`; the wrappers forward what they need.

License: MIT.
