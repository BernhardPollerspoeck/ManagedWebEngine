# ManagedWebEngine.Host.WinForms

The WinForms web view control of [ManagedWebEngine](https://github.com/BernhardPollerspoeck/ManagedWebEngine), an
embeddable web browser engine written in managed .NET. Windows only (`net11.0-windows`).

`WebView` is a thin wrapper of `WebViewCore` (ManagedWebEngine.Host.Core): it shows one page of an engine connection the
host passes in, with navigation, the back/forward history, events, zoom, the crash page with Reload and screen readers.
New features of the core appear on `WebView.Core` even before this wrapper forwards them.

## Use

The control contains no engine. The host builds one and passes its `IEngineConnection` before the control's handle is created. Recommended (#1488): renderer processes (`RendererProcessManager` of ManagedWebEngine.Ipc) with the sandbox and `RendererProcessOptions.RecommendedMemoryLimitBytes`, so a crash or a page that takes too much memory hits only its own page; `InProcessEngine.Start` of ManagedWebEngine.Core runs the engine in your process (tests, hosts that cannot start a second program). See ManagedWebEngine.Host.Core's README, "Recommended configuration".

```csharp
var view = new WebView { Dock = DockStyle.Fill, Connection = connection };
form.Controls.Add(view);
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.StateChanged += (_, _) => form.Text = view.Title;
view.ZoomFactor = 1.5;                                // 0.25 to 5
```

Every member must be used on the UI thread; the control reads the connection's messages there while its handle exists.

Proxy (#1481): the plain property `Proxy` (a `ProxySettings?`, null connects directly) sets the view's own proxy for all requests of its page; a change applies from the next navigation or reload on (see `ManagedWebEngine.Host.Core`).

Printing (#1304): `PrintAsync()` opens the operating system's print dialog owned by its form and prints the page with the same pages as `PrintToPdfAsync`; without a dialog it returns `NotAvailable`. See `WebViewCore.PrintAsync` in ManagedWebEngine.Host.Core.

## What the control does

- Draws the engine's frames (BGRA, premultiplied) from a bitmap at the control's DPI; use the per-monitor V2 DPI mode
  (`<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` with `ApplicationConfiguration.Initialize()`).
- Maps mouse, wheel (also horizontal), keys and typed characters onto the core's input. IME composition (#1384): the
  composition string (`WM_IME_COMPOSITION` with `GCS_COMPSTR`) is shown inline in the page's focused text field (the IME's
  own composition window is off), the result string commits it, an end without one cancels it; the composition and
  candidate window are placed at the page's caret (`ImmSetCompositionWindow`, `ImmSetCandidateWindow`).
- Forwards the core's events, among them `LoginFormsFound`, `LoginFieldFocused`, `LoginSubmitted` (#1392: password manager hooks: the login forms of a frame with their fields' kinds and bounds in view coordinates, the focus on such a field for a suggestion popup, a login the person submitted with username and passwords; keep the values out of logs) and `FillLogin(formId, frameOrigin, username, password)` (fills a login form as user input; refused when the frame's origin changed), `ContextMenuRequested` (#1296: a right click, Shift+F10 or the context menu key
  the page did not cancel; show your own `ContextMenuStrip` at `e.X`, `e.Y` with `LinkUrl`, `LinkText`, `MediaUrl`, `MediaKind`, `SelectionText`,
  `IsEditable`, `PageUrl`, `FrameUrl` and `SelectedNodeId`; "Save image as" is `Core.DownloadUrl(e.MediaUrl)`).
- Follows the page's cursor, draws the vertical scrollbar from the core's geometry (click the track, drag the thumb).
- Shows the crash page (a child control with Reload) when the page's renderer process died or hung.
- Copies to and pastes from the Windows clipboard (Ctrl+C, Ctrl+V in the page).
- Forwards the page's icon (#1298): `Favicon` (PNG bytes, at most 64 px, and the icon's URL; null while the page has none,
  reset by a committed navigation) and `FaviconChanged`; `Image.FromStream(new MemoryStream(view.Favicon.Png))` makes an image.
- Raises `AuthenticationRequested` when a navigation needs an HTTP login (Basic or Digest): set `UserName` and `Password`
  or `Cancel`, also later after `GetDeferral()` with `Complete()`; without a handler the server's 401 page is shown.
- Forwards `Authenticator` (#1386) to the core: an `IAuthenticator` of `ManagedWebEngine.Auth.Abstractions` that answers
  the page's WebAuthn calls (passkeys, security keys). On Windows it is the Windows authenticator by default (#1387:
  webauthn.dll; Windows' own dialog, owned by this view's form); set null or your own to replace it. Without one every
  call fails with NotAllowedError.
- Forwards `AuthenticatorPromptRequested` (#1388: insert or touch the security key, its PIN, choose an account, an error;
  answered with PIN, account or cancel) from the core; on Windows the Windows authenticator draws its own UI, so it is not raised there.
- Forwards `PasskeysOffered` and `ChoosePasskeyAsync` (#1427: the site's passkeys at a focused `autocomplete="... webauthn"`
  field while the page waits in a conditional `navigator.credentials.get`; the chosen one signs in) from the core.
- Exposes the page's accessibility tree to screen readers as accessible objects (MSAA, and UI Automation through
  WinForms' providers): roles, names, descriptions, values, states, bounds, the focused node and the default actions.
  The page's focus and change events name the node itself (its id as an application-defined object id, which the control
  resolves on `WM_GETOBJECT`), so a screen reader announces the focused link or field.

The F12 inspector for WinForms comes as its own package.
