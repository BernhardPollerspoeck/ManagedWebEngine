# ManagedWebEngine.Host.Wpf

A WPF control that shows a web page rendered by [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET. Windows only (`net11.0-windows`).

`WebView` is the WPF wrapper of the framework-neutral core `WebViewCore` (`ManagedWebEngine.Host.Core`): the core holds the logic (connection, navigation and history, zoom, scrolling, crash state, accessibility mirror), the control maps WPF's input onto it, draws its frames, scrollbar and crash page and maps its accessibility mirror onto UI Automation peers. The control's properties, methods and events forward to the core; `Core` gives the core itself, where new features (popups, dialogs, downloads, file upload, ...) appear first and only.

`WebView` contains no engine: the host creates one and passes its `IEngineConnection` (from `ManagedWebEngine.Host.Abstractions`).

```csharp
var view = new WebView { Connection = connection };   // set before the view is loaded
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.ZoomFactor = 1.5;                                // 0.25 to 5
view.Core.CursorChanged += (_, _) => { };              // the core: every feature, also those the view does not forward
```

- Properties (dependency properties, bindable): `Source` (the current URL; setting it navigates), `ZoomFactor`, and read-only `Title`, `Favicon`, `IsLoading`, `CanGoBack`, `CanGoForward`, `IsCrashed`.
- Methods: `Navigate(url)`, `GoBack()`, `GoForward()`, `Reload()`, `Stop()`. URLs are sent as they are: the host normalises typed addresses.
- Events: `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `TitleChanged`, `FaviconChanged`, `LinkClicked` (set `Handled` and the view does not navigate), `LoginFormsFound`, `LoginFieldFocused`, `LoginSubmitted` (#1392: password manager hooks: the login forms of a frame with their fields' kinds and bounds in view coordinates, the focus on such a field for a suggestion popup, a login the person submitted with username and passwords; keep the values out of logs) and `FillLogin(formId, frameOrigin, username, password)` (fills a login form as user input; refused when the frame's origin changed), `ContextMenuRequested` (#1296: a right click, Shift+F10 or the context menu key the page did not cancel; show your own menu at `e.X`, `e.Y` with `LinkUrl`, `LinkText`, `MediaUrl`, `MediaKind`, `SelectionText`, `IsEditable`, `PageUrl`, `FrameUrl` and `SelectedNodeId` for "Inspect"; "Save image as" is `Core.DownloadUrl(e.MediaUrl)`, which ends in `DownloadRequested`), `UnsafeUrlContinueRequested`, `AuthenticationRequested` (a navigation needs an HTTP login, Basic or Digest: set `UserName` and `Password` or `Cancel`, also later after `GetDeferral()` with `Complete()`; without a handler the server's 401 page is shown), `Error`, `Crashed`, `ConsoleMessageReceived`, `EngineMessageReceived` (every engine message of the view's page, for other parts on the same page such as an inspector).
- WebAuthn: `Authenticator` (#1386: an `IAuthenticator` of `ManagedWebEngine.Auth.Abstractions` that answers the page's WebAuthn calls, `navigator.credentials.create` and `get` for passkeys and security keys, after the engine has checked the RP ID and built the client data; null by default: every call fails with NotAllowedError), forwarded to the core.
- Authenticator prompts: `AuthenticatorPromptRequested` (#1388: insert or touch the security key, its PIN with the tries left, choose an account, an error; answered with PIN, account or cancel, `Closed` when the authenticator moves on), forwarded from the core; raised by the libfido2 authenticator, the default on Linux when libfido2-1 is installed.
- The page's icon (#1298): `Favicon` is the icon as PNG bytes (at most 64 px on each edge) and its URL, null while the page has none; a committed navigation resets it and `FaviconChanged` reports every change. The view offers the PNG bytes only, no ready bitmap: a `BitmapImage` with `StreamSource = new MemoryStream(view.Favicon.Png)` makes one.
- Frames: copied into a `WriteableBitmap` (BGRA, premultiplied) at the window's device scale; per-monitor DPI changes (`OnDpiChanged`) resize the page in device pixels. Zoom scales the device scale the view sends to the engine; the scroll position is kept proportionally.
- Input: mouse buttons, moves and leave, the wheel (120 per notch, one line), the keys the engine handles (arrows, Page Up/Down, Home, End, Space, Tab, Enter, Backspace, Delete, Ctrl+A/C/V/X), and text input. Space goes to the engine as a key but stays unhandled in WPF, so WPF still turns it into text input and a focused text field of the page gets the space. The IME is enabled on the page surface (#1384): WPF's text composition (`TextInputStart`, `TextInputUpdate`) goes to the page, which shows the composition underlined in its focused text field; the committed text commits it (an empty one cancels it), and the IME's composition and candidate window are placed at the page's caret. WPF's text composition has no cursor inside the composition, so the caret stays at its end. On Ctrl+V the control reads the clipboard and sends the text as `PasteText`; the engine's copies go to the clipboard.
- Cursor: the page's CSS cursor as the nearest WPF standard cursor. The vertical scrollbar is a WPF `ScrollBar` fed from the core's scrollbar geometry.
- With a renderer process per page (`RendererProcessManager` of `ManagedWebEngine.Ipc`), a crashed or hung page shows a crash page over the view with a Reload button.
- The view reads the connection's messages while it is loaded (`Loaded` to `Unloaded`), on the UI thread; one view per connection.

Printing (#1304): `PrintAsync()` opens the operating system's print dialog owned by its window and prints the page with the same pages as `PrintToPdfAsync`; without a dialog it returns `NotAvailable`. See `WebViewCore.PrintAsync` in ManagedWebEngine.Host.Core.

## Screen readers

`WebView` exposes the page to Narrator and NVDA through UI Automation peers. When an automation client first reaches the view, the core asks the engine for the page's accessibility tree and from then on applies every change; without a screen reader nothing is requested.

- Each node of the page's tree is a peer with its ARIA role as the control type (links are hyperlinks, headings text with their heading level, text fields edits, ...), its accessible name, description, states (focusable, focused, disabled, required) and bounds on screen (scrolled and zoomed).
- Patterns as in the Avalonia control: links, buttons, menu items and tabs offer Invoke, check boxes, switches and radio buttons Toggle, text fields and range controls Value (read only: the user types into the page), and nodes that expand or collapse ExpandCollapse; they send the node's Click action. SetFocus sends Focus.
- Changes of names, descriptions, values, toggle and expand states raise their property events, changed children reset the children cache, and a new focused node raises the focus event while the view has the keyboard focus.
