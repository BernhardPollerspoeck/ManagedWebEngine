# TinyMCE 6.8.5 (vendored, MIT)

The editor page of the manual execCommand check of #1421: open `editor.html` in the demo window (File, or the address bar
with its `file:` path) and try bold, a bulleted or numbered list, a link and typing in the inline editor.

- Upstream: npm `tinymce@6.8.5` (https://www.tiny.cloud/), MIT, see `license.txt`.
- Only what the page uses: `tinymce.min.js`, the silver theme, the dom model, the default icons, the lists and link plugins
  and the oxide skin, unchanged.
- State: the editor does not initialise in ManagedWebEngine yet. Its init stops with an uncaught
  `TypeError: Cannot convert undefined or null to object` after the theme, model, icons and plugin scripts were added, before
  the editor's theme and model are set; the missing engine API behind it is not found yet. The page works in Chrome.
