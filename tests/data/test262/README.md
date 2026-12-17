# test262 (vendored)

The ECMAScript conformance suite [test262](https://github.com/tc39/test262), run by
`tests/ManagedWebEngine.Conformance.Test262` (`tests/run-autotest.sh --test262` and the nightly workflow).

- Upstream: https://github.com/tc39/test262
- Commit: `380d42b73e4b386bdd4364655ca130b03c3ba735` (2026-11-30).
- Copied unchanged: `harness/`, `test/language/`, `test/built-ins/` and `test/intl402/` (the own engine's Intl row, #1410).
  Not copied: `test/staging/`,
  `test/annexB/` and the rest of the repository (tools, `features.txt`, documentation).
- License: BSD, see `LICENSE` (copied unchanged from the upstream repository).

`.gitattributes` keeps every file byte for byte (no line-ending conversion): some tests check line terminators.
