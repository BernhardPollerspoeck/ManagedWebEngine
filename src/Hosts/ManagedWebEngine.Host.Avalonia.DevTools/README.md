# ManagedWebEngine.Host.Avalonia.DevTools

The native F12 inspector of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine) as an Avalonia control: `DevToolsView`. It talks to the engine only through the host messages (`ManagedWebEngine.Host.Abstractions`), so it works across a process boundary later, and a host (Vandle) can show it as a tab like any other.

```csharp
var devTools = new DevToolsView { Connection = connection, Page = webView.Page };
webView.EngineMessageReceived += (_, message) => devTools.HandleMessage(message);   // the web view reads the connection
devTools.IsInspectorOpen = true;                                                   // when the tab is shown
```

- Elements: the DOM tree, loaded one level at a time when a node is expanded, kept up to date while the inspector is open.
- Hovering a node highlights the element in the page (content, padding, border and margin in the DevTools colours); selecting it shows its matched CSS rules (selector, declarations, source sheet and line, overridden declarations struck through), its box model and its computed style.
- "Select element": the next click in the page selects the element under the pointer.
- The control sends nothing until `IsInspectorOpen` is true; setting it to false clears the highlight.

License: MIT.
