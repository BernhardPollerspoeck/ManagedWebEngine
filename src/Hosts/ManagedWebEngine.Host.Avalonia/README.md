# ManagedWebEngine.Host.Avalonia

An Avalonia control that shows a web page rendered by [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET.

`WebView` is the Avalonia wrapper of the framework-neutral core `WebViewCore` (`ManagedWebEngine.Host.Core`): the core holds the logic (connection, navigation and history, zoom, scrolling, crash state, accessibility mirror), the view maps Avalonia's input onto it, draws its frames, scrollbar and crash page and maps its accessibility mirror onto Avalonia's automation peers. The view's properties, methods and events forward to the core; `Core` gives the core itself, where new features (popups, dialogs, downloads, file upload, ...) appear first and only.

`WebView` contains no engine: the host creates one and passes its `IEngineConnection` (from `ManagedWebEngine.Host.Abstractions`). The control shows the page's frames at the window's scale factor, a vertical scrollbar, and forwards pointer, wheel and scroll keys to the engine, as well as typed text (`TextInput`), Backspace, Delete and the Ctrl+A/C/X/V shortcuts for the page's text fields; on Ctrl+V it reads the window's clipboard and sends the text as `PasteText`.

```csharp
var view = new WebView { Connection = connection };   // set before the view is shown
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.ZoomFactor = 1.5;                                // 0.25 to 5
view.Core.CursorChanged += (_, _) => { };              // the core: every feature, also those the view does not forward
```

- Properties (Avalonia properties, bindable): `Source` (the current URL; setting it navigates), `Title`, `IsLoading`, `CanGoBack`, `CanGoForward`, `ZoomFactor`, `IsCrashed`, `IsUserAgentMasked`, `MaskedSite`; plain properties `UrlCheck`, `UserAgentMasks`, `UserAgentMaskTest` (below).
- Methods: `Navigate(url)`, `GoBack()`, `GoForward()`, `Reload()`, `Stop()`, `ShowUserAgentMaskWarning()`, `EndUserAgentMask(site)`. URLs are sent as they are: the host normalises typed addresses.
- Events: `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `TitleChanged`, `LinkClicked` (set `Handled` and the view does not navigate), `NewWindowRequested` (a popup: set `e.NewWindow` to the `Core` of a new `WebView` in a new window, then show it; left null the popup is declined), `WindowCloseRequested` (the page called `window.close()`: close its window and call `Core.ClosePage()`), `UnsafeUrlContinueRequested` (set `Handled` and the view does not go on to the flagged URL), `UserAgentMaskRequested`, `UserAgentMaskActive`, `UserAgentMaskEnded` (below), `Error` (engine faults and failures while talking to the engine), `Crashed` (the page's renderer process died or stopped responding, `PageCrashed`), `EngineMessageReceived` (every engine message of the view's page, for other parts on the same page such as the inspector `DevToolsView` of `ManagedWebEngine.Host.Avalonia.DevTools`).
- URL check (e.g. Safe Browsing): `UrlCheck` takes an `IUrlCheck` (`ManagedWebEngine.UrlCheck.Abstractions`). The view holds no engine, so the host's composition root passes it on when it builds the engine (`EngineServices.UrlCheck`, in process). The engine then checks every top-level and iframe navigation to an http or https URL, and every redirect target, before it loads it, waits at most 2 s (then it loads the page anyway: fail open, as for an unknown verdict or a failing check), and shows its red warning page for malware, phishing and unwanted software, with "Back to safety" (back in the view's history, or about:blank) and "Continue anyway". Continue raises `UnsafeUrlContinueRequested` (URL and threat); unless a handler sets `Handled`, the view lets the person go on and the page loads in place of the warning. The check does not reach an engine in a renderer process.
- Browser identity: `UserAgentMasks` (the shared `UserAgentMaskList`, default `UserAgentMaskList.Default`, one list per process), `UserAgentMaskTest` (the split view's test side, set before navigating), `IsUserAgentMasked` and `MaskedSite` (Avalonia properties), `ShowUserAgentMaskWarning()`, `EndUserAgentMask(site)` and the events `UserAgentMaskRequested` (set `Cancel` and the site is not added to the list), `UserAgentMaskActive` and `UserAgentMaskEnded`, forwarded from the core (see `ManagedWebEngine.Host.Core`). A sample flow: a "page does not work?" button opens a second view with `UserAgentMaskTest` next to the first (another page id on the same engine); if only the test side works, `ShowUserAgentMaskWarning()` on the first view lets the person confirm on the engine's warning page, and the page loads masked. The demo window does exactly this.
- With a renderer process per page (`RendererProcessManager` of `ManagedWebEngine.Ipc`), a crashed or hung page shows a crash page over the view with a Reload button; `Reload()` (or a navigation) starts a new renderer for the page and hides it.
- Zoom scales the device scale the view sends to the engine, so the viewport in CSS px shrinks or grows accordingly; the scroll position is kept proportionally.
- The view reads the connection's messages while it is in the visual tree, on the UI thread; one view per connection.
- Kept in the wrapper because they are Avalonia's own: the mapping of Avalonia's keys to DOM key names and of its cursors, the clipboard, and the focus proxy of the page surface (below).

## Screen readers

`WebView` exposes the page to screen readers through Avalonia's automation peers: UI Automation on Windows (Narrator, NVDA) and AT-SPI on Linux (Orca; Avalonia 12.1's X11 backend brings it, it turns on when the desktop's accessibility bus is enabled).

- When an automation client first reaches the view, it asks the engine for the page's accessibility tree (`GetAccessibilityTree`) and from then on applies every `AccessibilityTreeChanged`. Without a screen reader nothing is requested.
- The view's peer (a pane named after the page title) holds the document node and the scrollbar; every node of the tree is a child peer: the ARIA role as control type (link as Hyperlink, heading as Text with its heading level, textbox as Edit, landmarks as groups with their landmark type, ...), name, description as help text, enabled, focusable and focused states, and its bounds scrolled and zoomed in window coordinates, which Avalonia maps to the screen.
- Patterns: links, buttons, menu items and tabs offer Invoke, check boxes, switches and radio buttons Toggle (state from checked and mixed); both send the node's `Click` action. Text fields, combo boxes and range controls offer Value; setting it from the screen reader is not supported (the user types into the page). Focus and BringIntoView send the `Focus` and `ScrollIntoView` actions.
- Focus moves inside the page (Tab, a click, a script) are announced like in a browser: Avalonia raises the platform's focus event only for its own controls, so an invisible focus proxy on the page surface takes the keyboard focus whenever the page's focused node changes, and its peer is that node's peer. Keys and typed text bubble up to the page surface and reach the engine as before. The proxy takes the focus only while the keyboard focus is in the page (a script's focus does not pull it out of the address bar) and only while a screen reader follows the view; without one the focus stays on the page surface as before.

Gaps (Avalonia 12.1):

- Hit testing (mouse or touch exploration) ends at the view: Avalonia's embedded-root interface, which would pass it on to the page's nodes, cannot be implemented outside Avalonia.
- The engine's `Click` action follows links and focuses other elements; it does not toggle check boxes yet, so Toggle changes nothing until the engine does.

Manual check with Narrator (Windows): start the demo window, open a page with headings, links and a form, start Narrator (Ctrl+Win+Enter) and click into the page. Narrator's scan mode (Caps Lock+Space) reads the headings (H), links (K) and form fields (F) with their names; Caps Lock+Enter on a link follows it. Tab and Shift+Tab move through the page's links and form fields, and Narrator announces each one as it gets the focus (its name and role, e.g. "Next page, link"); typing into a focused text field still reaches the page. Accessibility Insights or Inspect.exe shows the tree under the view's pane.

License: MIT.
