# ManagedWebEngine.Host.DevTools.Core

The framework-neutral core of the F12 inspector of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine): the models and commands of the Elements, Console, Network, Sources, Performance and Memory tabs, with no UI types. A view in Avalonia (`ManagedWebEngine.Host.Avalonia.DevTools`), WPF or WinForms binds to it; it talks to the engine only through the host messages (`ManagedWebEngine.Host.Abstractions`).

```csharp
var inspector = new DevToolsInspector(message => _ = connection.SendAsync(message).AsTask()) { Page = page };
webView.EngineMessageReceived += (_, message) => inspector.HandleMessage(message);   // on the UI thread
inspector.IsOpen = true;                                                             // when the inspector is shown
```

- `Elements`: the DOM tree (`Roots`, `DomTreeNode.Children`; setting `IsExpanded` loads a node's children), `Select`, `Hover`/`EndHover` (the highlight in the page), `Styles` and `BoxModel` of the selected node, `InspectMode` ("Select element"), `Inspect(nodeId)` ("Inspect" of a context menu with its `SelectedNodeId`, #1296) and `Revealed` when the picked or inspected element is found.
- `Console`: `Entries` (page lines with level and source, echoed inputs, results as `RemoteObjectNode`, which loads an object's own properties when expanded, and exceptions), `LevelFilter`, `Input` with `Submit` and `StepHistory`, `Clear`.
- `Network`: `Rows` in start order with their texts and `Details()`, `TypeFilter`, `PreserveLog`, `SelectedRow` (fetches the response body); the engine sends network events only after `SetNetworkEnabled`, which opening sends.
- `Sources`: `Scripts`, `ShownScript`, `Breakpoints` and `ToggleBreakpoint`, `PauseOnExceptions`, `Paused` with `SelectedFrame`, `SelectFrame` and `Scopes`, `ResumeOrPause` and `Step`.
- `Performance` and `Memory`: set `IsActive` while the tab is shown; while it is and the inspector is open the model sends `GetPerformanceMetrics` at once and then once a second, with at most one request outstanding (pass a `TimeProvider` to the inspector to drive the clock in tests). `Performance`: `FramesPerSecond`, `ScriptMsPerSecond`, `StyleMsPerSecond`, `LayoutMsPerSecond`, `PaintMsPerSecond`, `RasterMsPerSecond` from the latest two snapshots, `LastFrame`, `InputLatencies` (per kind of input p50 / p95 / max of the engine and the host part), `LongTasks` (newest first, at most 100, each once) and `Clear`. `Memory`: `ProcessFigures` and `PageFigures` (name and text) and the raw `Process` and `Content` of the latest snapshot.
- `DevToolsCommands`: the command names and their keys (F8, F10, F11, Shift+F11 via `ForKey`; the select-element toggle), run with `inspector.Execute(command)`, so every view binds the same keys. `DevToolsText`: the texts the inspector shows.
- The models raise `INotifyPropertyChanged` and use `ObservableCollection<T>`; call them on one thread (the UI thread).

License: MIT.
