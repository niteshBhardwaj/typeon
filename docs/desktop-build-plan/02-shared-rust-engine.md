# 2. Connect the shared Rust checker to the Windows client

[Build plan](README.md) · Previous: [Widget and inline corrections](01-widget-and-inline-corrections.md) · Next: [Host integrations](03-host-integrations.md)

**Deliverable.** C# sends UTF-8 paragraph snapshots to a Rust DLL and receives range-checked suggestions. The same pure checker can later run in the optional Word companion through WebAssembly or a service. Implement the first three steps while building the badge.

## 1. Define responsibilities

| Directory | Responsibility |
|---|---|
| `engine/crates/checker` | Pure Rust rules, tokenization, Unicode indexing, dictionaries, scoring and overlap resolution. Independent of OS and UI. |
| `engine/crates/checker-ffi` | A small C-compatible API; buffer ownership, ABI version, validation and error handling. |
| `apps/windows` | Thin bindings, background scheduling, host snapshots, coordinate conversion, applying edits, UI and accessibility. |
| `fixtures` | Versioned synthetic text, expected spans, replacements, host mapping cases, and user-visible outcomes. Shared across Rust, C# and adapter tests. |
| `services` and `integrations` | Add as needed for hosted model calls, account sync, Word and browser companions. |

Native clients assign opaque editor/paragraph IDs and strictly increasing revisions within the active editing session. Rust receives immutable text snapshots. OS handles, host editing rights, and screen coordinates stay in the adapter.

## 2. Freeze a small interface first

Use a Rust `cdylib` for a Windows DLL. Export C functions with fixed-width status values, explicit lengths, and opaque handles. Use JSON in UTF-8 for the first *per-paragraph* analysis request and reply. Make a binary format a later, measured optimization. A proposed C header skeleton follows.

```c
#include <stddef.h>
#include <stdint.h>

typedef struct Checker Checker;
typedef struct {
    uint8_t *data;
    size_t len;
} CheckerBytes;

uint32_t checker_abi_version(void);
int32_t checker_create(Checker **out);
int32_t checker_analyze(Checker *checker, const uint8_t *request,
                        size_t len, CheckerBytes *out);
void checker_bytes_free(CheckerBytes bytes);
void checker_destroy(Checker *checker);
```

Define ABI v1 as synchronous on a worker, one in-flight call per handle. The caller owns input until return. Rust allocates output as a boxed byte slice, initializes it to null/zero on failure, and frees it only through `checker_bytes_free`. Never reconstruct a vector using a guessed capacity. Free owned outputs once, even for a malformed response. Destroy only after the worker finishes. Reject unsupported ABI and payload versions during startup. Validate pointers, lengths, UTF-8 and range bounds before use. Prevent a Rust panic from unwinding across the C boundary. [Rust foreign-function interface](https://doc.rust-lang.org/nomicon/ffi.html)

## 3. Define what a suggestion means

A v1 request includes the following fields.

```json
{
  "schemaVersion": 1,
  "editorId": "editor-A",
  "paragraphId": "p1",
  "revision": 7,
  "locale": "en-US",
  "text": "We was ready.",
  "preferencesVersion": 2
}
```

Echo the identity, revision and preferences version in the response. Each suggestion has an occurrence ID, stable rule ID, category, source, original text, half-open UTF-16 range, replacement options, and a user-readable explanation. For the demo, return `start=3`, `end=6`, `original="was"` and `replacement="were"`. Keep all suggestions from a snapshot attached to that revision. Store a small prefix/suffix in memory for edit verification. A repeated word elsewhere does not identify the intended occurrence.

- Rust strings are UTF-8. Build character-boundary and UTF-16-offset mappings while walking a paragraph. Never index a Rust string with a UTF-16 number. Preserve the original string and line endings. If a model requires normalized text, maintain a reversible mapping back to original offsets.
- C# strings use UTF-16 code units. UI Automation navigation units and Office ranges are host-defined. Verify the host’s returned substring, especially around emoji, combining marks, line breaks and formatting runs. Keep whole grapheme clusters intact when displaying and applying edits.
- Pin a regression fixture such as `😀 We was ready.`. The expected range for `was` is `[6, 9)` in UTF-16. Include repeated words, right-to-left text, composed/decomposed accents, CJK, Indic scripts, and mixed CRLF/LF. The C# integration must pass by decoding the real native library result.

## 4. Package the bindings

Create a Cargo workspace in `engine/Cargo.toml` with members `crates/checker` and `crates/checker-ffi`. Give the second package the name `checker-ffi`, a path dependency on `checker`, and the following library declaration. This names the Windows artifact `writing_engine.dll`.

```toml
[lib]
name = "writing_engine"
crate-type = ["cdylib"]
```

From the repository root, use these first build commands after adding the C exports. On a Windows x64 development machine with the MSVC build tools installed, run:

```powershell
rustup target add x86_64-pc-windows-msvc
cargo test --manifest-path engine/Cargo.toml --workspace
cargo build --manifest-path engine/Cargo.toml -p checker-ffi --release --target x86_64-pc-windows-msvc
```

With Cargo's default build directory, pick up the library from `engine/target/<target>/release/`. In the C# client’s first smoke test, load it, assert the ABI version, analyze the sample paragraph, copy the response, and release both the buffer and handle. Make this pass from a clean checkout on each supported Windows architecture before implementing more rules.

Build a release DLL for each supported process architecture using the Rust MSVC target. Use source-generated `LibraryImport` with matching C calling convention, `nuint` for `size_t` and a safe wrapper for the handle. Resolve the library from the installed app bundle. Copy bytes before freeing Rust’s result.

Generate or check the public header in CI. Assert symbol names, sizes, alignment, ABI version, and request/response examples on each architecture. A pinned Rust toolchain, Cargo.lock, pinned SDK versions, and packaged native dependencies make a release reproducible. [C# native interop](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/pinvoke-source-generation)

## 5. Schedule local and remote work

1. On an edit event, increment the revision, mark the touched paragraphs dirty, and coalesce rapid events. Start with a short trailing debounce and tune it using the [latency tests](06-testing-and-release.md). Prioritize the visible paragraph and adjacent context.
2. Run fast rules locally. Reuse paragraph results keyed to text, locale, dictionary, rule-pack and preference versions. Bound the cache and clear it on exclusion, document close, or an account/workspace change. Suppress duplicate or conflicting spans using deterministic priority.
3. Cancel queued obsolete jobs. For work already in progress, allow completion on the worker and discard a mismatched reply. For chunks or hosted jobs, add cooperative cancellation, deadlines, and bounded concurrency. Do not cancel a native handle by freeing it underneath a running call.
4. Compare editor identity, paragraph revision and preference generation again on the UI side. If an edit invalidates a paragraph index or splits/joins paragraphs, rebuild the affected IDs and dismiss their old cards. A focus switch also invalidates the old UI delivery token.
5. Keep hosted inference separate from this synchronous ABI. Send authorized context to the service asynchronously. Feed a structured response through the same range validation, ranking, and stale-result checks. Keep local checks available on timeout or network loss.

## 6. Prove the contract survives failure

Run Rust unit tests, then a tiny native-client smoke test on a Windows runner, followed by tests that load the *packaged* library. Exercise malformed UTF-8, empty input, bad offsets, schema mismatch, very long paragraphs, simultaneous documents, and repeated create/free cycles. Exercise native edit actions through an independent synthetic host. Reject a stale response even if the latest text again contains the same phrase. Pass when the same fixture produces the same spans and semantic result through Rust and the packaged C# client and the app stays responsive on every error path.
