# ManagedWebEngine.Host.Avalonia.DevTools

The native F12 inspector of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine) as an Avalonia control: `DevToolsView`. It talks to the engine only through the host messages (`ManagedWebEngine.Host.Abstractions`), so it works across a process boundary later, and a host (Vandle) can show it as a tab like any other. Its logic lives in the framework-neutral `ManagedWebEngine.Host.DevTools.Core`, which the control is a view over.

```csharp
var devTools = new DevToolsView { Connection = connection, Page = webView.Page };
webView.EngineMessageReceived += (_, message) => devTools.HandleMessage(message);   // the web view reads the connection
devTools.IsInspectorOpen = true;                                                   // when the tab is shown
```

- Elements: the DOM tree, loaded one level at a time when a node is expanded, kept up to date while the inspector is open.
- Hovering a node highlights the element in the page (content, padding, border and margin in the DevTools colours); selecting it shows its matched CSS rules (selector, declarations, source sheet and line, overridden declarations struck through), its box model and its computed style.
- "Select element": the next click in the page selects the element under the pointer.
- Console: the page's console lines, filtered by level, each with a link to its source and line (`SourceLinkClicked` tells the host, which shows the source); an input line evaluates JavaScript in the page (Up and Down walk the history), and objects in a result expand into their properties.
- Network: every request of the page while the inspector is open, in start order, with method, status, type, size and time; filter by type, "Preserve log" (otherwise a navigation clears the list), Clear; the selected request's headers, timing and response (text or image).
- Sources: the scripts of the page and their source with line numbers (only pages loaded while the inspector is open can be debugged: reload a page that was open before); a click on a line number sets or removes a breakpoint. While the page is paused a banner shows why, the current line is marked, and the call stack and the scopes of the selected frame (expandable) are shown; Resume or Pause (F8), Step over (F10), Step into (F11), Step out (Shift+F11), pause on uncaught or all exceptions. While paused, the console evaluates on the selected frame.
- Performance: the live figures of the page, about once a second while the tab is shown: frames per second; the milliseconds per second spent in script, style, layout, paint and raster; the phase durations of the latest frame; the input latency of keys, wheel and pointer, each as p50 / p95 / max of the engine part (input to frame) and the host part (frame to drawn). Below them the page's long tasks (over 50 ms; time, duration, kind, script), newest first, with Clear.
- Memory: about once a second while the tab is shown, "Process" (the engine process's working set, private bytes, managed heap, bytes allocated in total, garbage collections of generations 0, 1 and 2 and the GC pause time) and "Page" (documents, DOM nodes, event listeners, workers, decoded images and canvases with their bytes); a figure the engine does not know shows "–".
- The Performance and Memory tabs ask the engine for figures only while they are selected and the inspector is open.
- The control sends nothing until `IsInspectorOpen` is true; setting it to false clears the highlight.
- `Inspect(nodeId)` opens the inspector and selects a node in the tree: "Inspect" of a context menu, with the `SelectedNodeId` of the web view's `ContextMenuRequested` (#1296).

License: MIT.
