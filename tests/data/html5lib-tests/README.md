# html5lib-tests (vendored)

The tree-construction tests of [html5lib-tests](https://github.com/html5lib/html5lib-tests), run by
`tests/ManagedWebEngine.Conformance.Html5Lib` inside `tests/run-autotest.sh`.

- Upstream: https://github.com/html5lib/html5lib-tests
- Commit: `9329e64694e7835d0dcff9811e22856ef6ad16f9` (2026-06-22), the last commit that contains `tree-construction/`.
  The next commit (`224991ec10db04f056a89eed8b0bd8695fd2950e`, 2026-06-26) moved the tree-construction tests to
  web-platform-tests (`html/syntax/parsing`), where they are maintained from then on.
- Copied: `tree-construction/*.dat` and `tree-construction/README.md` (the format), unchanged. Not copied: the
  `tree-construction/scripted/` tests (they need script execution), the tokenizer, serializer and encoding tests.
- License: MIT, see `LICENSE` (copied unchanged from the upstream repository).

`.gitattributes` keeps the `.dat` files byte for byte (no line-ending conversion), as upstream does.
