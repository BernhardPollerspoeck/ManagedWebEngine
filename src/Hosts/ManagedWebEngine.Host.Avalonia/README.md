# ManagedWebEngine.Host.Avalonia

An Avalonia control that shows a web page rendered by [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET.

`WebView` contains no engine: the host creates one and passes its `IEngineConnection` (from `ManagedWebEngine.Host.Abstractions`). The control shows the page's frames at the window's scale factor, a vertical scrollbar, and forwards pointer, wheel and scroll keys to the engine, as well as typed text (`TextInput`), Backspace, Delete and the Ctrl+A/C/X/V shortcuts for the page's text fields; on Ctrl+V it reads the window's clipboard and sends the text as `PasteText`.

```csharp
var view = new WebView { Connection = connection };   // set before the view is shown
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.ZoomFactor = 1.5;                                // 0.25 to 5
```

- Properties (Avalonia properties, bindable): `Source` (the current URL; setting it navigates), `Title`, `IsLoading`, `CanGoBack`, `CanGoForward`, `ZoomFactor`.
- Methods: `Navigate(url)`, `GoBack()`, `GoForward()`, `Reload()`, `Stop()`. URLs are sent as they are: the host normalises typed addresses.
- Events: `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `TitleChanged`, `LinkClicked` (set `Handled` and the view does not navigate), `Error` (engine faults and failures while talking to the engine), `EngineMessageReceived` (every engine message of the view's page, for other parts on the same page such as the inspector `DevToolsView` of `ManagedWebEngine.Host.Avalonia.DevTools`).
- Zoom scales the device scale the view sends to the engine, so the viewport in CSS px shrinks or grows accordingly; the scroll position is kept proportionally.
- The view reads the connection's messages while it is in the visual tree, on the UI thread; one view per connection.

## Screen readers

`WebView` exposes the page to screen readers through Avalonia's automation peers: UI Automation on Windows (Narrator, NVDA) and AT-SPI on Linux (Orca; Avalonia 12.1's X11 backend brings it, it turns on when the desktop's accessibility bus is enabled).

- When an automation client first reaches the view, it asks the engine for the page's accessibility tree (`GetAccessibilityTree`) and from then on applies every `AccessibilityTreeChanged`. Without a screen reader nothing is requested.
- The view's peer (a pane named after the page title) holds the document node and the scrollbar; every node of the tree is a child peer: the ARIA role as control type (link as Hyperlink, heading as Text with its heading level, textbox as Edit, landmarks as groups with their landmark type, ...), name, description as help text, enabled, focusable and focused states, and its bounds scrolled and zoomed in window coordinates, which Avalonia maps to the screen.
- Patterns: links, buttons, menu items and tabs offer Invoke, check boxes, switches and radio buttons Toggle (state from checked and mixed); both send the node's `Click` action. Text fields, combo boxes and range controls offer Value; setting it from the screen reader is not supported (the user types into the page). Focus and BringIntoView send the `Focus` and `ScrollIntoView` actions.

Gaps (Avalonia 12.1):

- A focus move inside the page is not announced as a focus event: Avalonia raises the platform's focus event only for its own controls (its embedded-root interface cannot be implemented outside Avalonia). The focused node reports its focus when the screen reader asks, and Tab still moves the page's focus, but Narrator and Orca do not follow it on their own; read the page with their scan or browse keys.
- Hit testing (mouse or touch exploration) ends at the view, for the same reason.
- The engine's `Click` action follows links and focuses other elements; it does not toggle check boxes yet, so Toggle changes nothing until the engine does.

Manual check with Narrator (Windows): start the demo window, open a page with headings, links and a form, start Narrator (Ctrl+Win+Enter) and click into the page. Narrator's scan mode (Caps Lock+Space) reads the headings (H), links (K) and form fields (F) with their names; Caps Lock+Enter on a link follows it. Accessibility Insights or Inspect.exe shows the tree under the view's pane.

License: MIT.
