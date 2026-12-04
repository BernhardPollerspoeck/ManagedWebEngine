# ManagedWebEngine.Host.Skia

The raw SkiaSharp host of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an embeddable browser engine in managed .NET: it draws a `WebViewCore` (`ManagedWebEngine.Host.Core`) into an `SKCanvas`, for custom integrations that render with Skia themselves (games, own UI toolkits).

```csharp
var core = new WebViewCore(uiContext) { Connection = connection };
core.SetViewport(width - WebViewSkiaPainter.ScrollbarWidth, height, scale);   // the page area, the scrollbar strip beside it
core.StartReading();
core.FrameReceived += (_, _) => RequestRedraw();
core.StateChanged += (_, _) => RequestRedraw();

// In the integration's paint callback, in view units:
WebViewSkiaPainter.Paint(core, canvas);

// Input: pointer, wheel, keys and text go to the core (core.SendPointer, ...); presses on the scrollbar and the crash page:
var track = WebViewSkiaPainter.ScrollbarTrack(core);
core.Scrollbar.Press(track, x, y);                 // then Drag(track, y) and Release()
if (core.IsCrashed && WebViewSkiaPainter.ReloadButton(core).Contains(x, y)) core.Reload();
```

`Paint` draws the page area white, the latest frame over it at one device pixel per target pixel (the canvas's transform maps view units to the target), the vertical scrollbar in a strip of `ScrollbarWidth` right of the page area, and the crash page with its Reload button over both while the page's renderer is gone. Everything else (navigation, history, zoom, events, accessibility) is the core's: new features appear on `WebViewCore`.

SkiaSharp follows the version of the repository's `Directory.Packages.props` (the one Avalonia ships), so the package can live in an Avalonia process.

License: MIT.
