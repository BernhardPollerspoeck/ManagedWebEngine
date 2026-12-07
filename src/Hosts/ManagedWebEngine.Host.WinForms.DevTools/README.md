# ManagedWebEngine.Host.WinForms.DevTools

The native F12 inspector of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine) as a WinForms user
control: `DevToolsView`. Windows only (`net11.0-windows`). It talks to the engine only through the host messages
(`ManagedWebEngine.Host.Abstractions`). Its logic lives in the framework-neutral `ManagedWebEngine.Host.DevTools.Core`, which
the control is a view over; it has the tabs and the behaviour of the Avalonia inspector (`ManagedWebEngine.Host.Avalonia.DevTools`).

```csharp
var devTools = new DevToolsView { Dock = DockStyle.Fill, Connection = connection, Page = webView.Page };
webView.EngineMessageReceived += (_, message) => devTools.HandleMessage(message);   // the web view reads the connection
devTools.IsInspectorOpen = true;                                                   // when the inspector is shown
```

- Elements: the DOM tree, loaded one level at a time when a node is expanded, kept up to date while the inspector is open.
  Hovering a node highlights the element in the page; selecting it shows its matched CSS rules (selector, declarations,
  source sheet and line, overridden declarations struck through), its box model and its computed style. "Select element":
  the next click in the page selects the element under the pointer.
- Console: the page's console lines, filtered by level, each with a link to its source and line (`SourceLinkClicked` tells
  the host); an input line evaluates JavaScript in the page (Up and Down walk the history), and objects in a result expand
  into their properties.
- Network: every request of the page while the inspector is open, in start order, with method, status, type, size and
  time; filter by type, "Preserve log" (otherwise a navigation clears the list), Clear; the selected request's headers,
  timing and response (text or image).
- Sources: the scripts of the page and their source with line numbers (only pages loaded while the inspector is open can be
  debugged: reload a page that was open before); a click on a line number sets or removes a breakpoint. While the page is
  paused a banner shows why, the current line is marked, and the call stack and the scopes of the selected frame
  (expandable) are shown; Resume or Pause (F8), Step over (F10), Step into (F11), Step out (Shift+F11), pause on uncaught or
  all exceptions. While paused, the console evaluates on the selected frame.
- Performance: a row of live figures, updated about once a second while the tab is selected: frames per second; script,
  style, layout, paint and raster in milliseconds per second; the phase durations of the latest frame. Below them the
  page's long tasks (over 50 ms) with the time they started, their duration, what took most of them and their script,
  newest first, and Clear.
- Memory: the engine process's memory ("Process": working set, private bytes, managed heap, allocated in total, garbage
  collections of generations 0, 1 and 2, GC pause time) and what the page holds ("Page": documents, DOM nodes, event
  listeners, workers, decoded images and canvas surfaces with their bytes), updated about once a second while the tab is
  selected; a value that is not known shows "–".
- Performance and Memory ask the engine for figures only while their tab is selected and the inspector is open.
- The control sends nothing until `IsInspectorOpen` is true; setting it to false clears the highlight.

Every member must be used on the UI thread.

License: MIT.
