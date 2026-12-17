# TinyMCE 6.8.5 (vendored, MIT)

The editor page of the manual execCommand check of #1421: open `editor.html` in the demo window (File, or the address bar
with its `file:` path) and try bold, a bulleted or numbered list, a link and typing in the inline editor.

- Upstream: npm `tinymce@6.8.5` (https://www.tiny.cloud/), MIT, see `license.txt`.
- Only what the page uses: `tinymce.min.js`, the silver theme, the dom model, the default icons, the lists and link plugins
  and the oxide skin, unchanged.
- State: the editor starts and edits in ManagedWebEngine (#1432): bold, lists, links, typing and Ctrl+B, checked end to end
  by `TinyMceEditorTests` in Host.Headless.Tests (screenshot `editing/tinymce.png`).
- The manual check of #1421 (bold, a list, a link and typing in this page) is #1432's: open the page in the demo window.
