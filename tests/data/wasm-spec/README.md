# WebAssembly spec test suite (vendored)

The `.wast` scripts of the official WebAssembly test suite, read by `tests/ManagedWebEngine.Wasm.Text` (WAT parser,
binary encoder and WAST script reader) and measured by the spec test runner of the WebAssembly epic.

- Upstream: https://github.com/WebAssembly/testsuite (the amalgamated mirror of https://github.com/WebAssembly/spec/tree/main/test/core and the proposal repositories)
- Commit: `9caf65f18b7769027564a44649a3c54ed7488d40` (2026-12-03).
- License: Apache-2.0, see `LICENSE` (copied unchanged from the upstream repository).
- Files are copied byte for byte; `.gitattributes` turns off line-ending conversion.

## Selected folders

- `core/` ← the repository root's `*.wast`: the core tests of WebAssembly 3.0, which contain WebAssembly 2.0 with SIMD and
  the merged proposals exception handling (`throw`, `throw_ref`, `try_table`, `tag`), tail calls (`return_call*`),
  function references (`call_ref`, `br_on_null`, `ref_as_non_null`, ...) and GC (`struct`, `array`, `i31`, `ref_test`,
  `ref_cast`, `br_on_cast`, `type-*`, ...).
- `proposals/threads/` ← `proposals/threads/` (atomics and shared memories; not merged into 3.0, the proposal's own state).
- `legacy/` ← `legacy/` (the legacy exception handling with `try`, `catch`, `catch_all`, `delegate` and `rethrow`, which
  `try_table` replaced in 3.0; #1311).

## Left out

Not vendored, as the ticket's scope excludes these proposals:

- memory64 and 64-bit tables: every `*64.wast` except `i64.wast` and `f64.wast` (those two are the core tests of the
  `i64` and `f64` value types and use no 64-bit memory or table; they are vendored), that is `address64`, `align64`,
  `binary_leb128_64`, `bulk64`, `call_indirect64`, `endianness64`, `float_memory64`, `load64`, `memory64`, `memory_copy64`,
  `memory_fill64`, `memory_grow64`, `memory_init64`, `memory_redundancy64`, `memory_trap64` and the `table*64` files
  (`table64`, `table_copy64`, `table_fill64`, `table_get64`, `table_grow64`, `table_init64`, `table_set64`,
  `table_size64`), and `memory64-imports.wast`, `table_copy_mixed.wast`. A name ending in `64` alone decides nothing:
  `simd_load64_lane.wast` and `simd_store64_lane.wast` (64-bit lanes in 32-bit memories) are vendored too.
- multi-memory: `memory-multi.wast`, `simd_memory-multi.wast` and the files whose modules use more than one memory:
  `address0`, `address1`, `align0`, `binary0`, `data0`, `data1`, `data_drop0`, `exports0`, `float_exprs0`,
  `float_exprs1`, `float_memory0`, `imports0`-`imports4`, `instance`, `linking0`-`linking3`, `load0`-`load2`,
  `memory_copy0`, `memory_copy1`, `memory_fill0`, `memory_grow`, `memory_init0`, `memory_size0`-`memory_size3`,
  `memory_size_import`, `memory_trap0`, `memory_trap1`, `start0`, `store0`-`store2`, `traps0` (all `.wast`).
- relaxed SIMD: `relaxed_*.wast`, `i16x8_relaxed_q15mulr_s.wast`, `i32x4_relaxed_trunc.wast`, `i8x16_relaxed_swizzle.wast`.
- `custom/` (the custom annotations proposal).
- The other proposal folders (`compact-import-section`, `custom-descriptors`, `custom-page-sizes`,
  `extended-name-section`, `wide-arithmetic`).
- `proposals/threads/memory.wast`: it follows the rule before WebAssembly 3.0, where limits above 2^32 of a 32-bit memory
  are malformed text; core 3.0 (`core/memory.wast`) makes the same module well-formed but invalid, so one parser cannot
  read both.

## Known deviations (left out of the counts)

The spec test runner leaves these assertions out (`tests/ManagedWebEngine.Conformance.WasmSpec/KnownDeviations.cs`, #1599);
report.md names them under "Left out":

- `proposals/threads/imports.wast` lines 309, 313 and 317: they expect a module with two tables (two imported, one
  imported and one defined, two defined) to be invalid with "multiple tables". That is the rule before WebAssembly 3.0;
  core 3.0 allows several tables (reference types, merged in 2.0; `core/table.wast` and `core/imports.wast` test it), and
  the engine follows core. The threads proposal's folder has not been rebased onto 3.0.

## Updating

1. Download the testsuite at the new commit (`https://codeload.github.com/WebAssembly/testsuite/tar.gz/<commit>`).
2. Replace `core/` with the root `*.wast` files, `proposals/threads/` and `legacy/` with those folders, then remove the files listed
   under "Left out" (check new files for memory64, multi-memory and relaxed SIMD: a module with two memories, an `i64`
   memory or table, a `relaxed_` instruction).
3. Copy `LICENSE` unchanged and update the commit above.
4. Run `dotnet run --project tests/ManagedWebEngine.Wasm.Text.Tests`: every file must be read.
