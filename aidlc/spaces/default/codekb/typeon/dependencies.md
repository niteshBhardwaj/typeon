# Dependencies

| Consumer | Dependency and boundary |
| --- | --- |
| Windows executable | Engine, Focus and Badge C# projects. Badge also references Focus. The Engine project builds `writing_engine.dll` via Cargo and copies it alongside the application and test outputs. |
| Engine and Focus libraries, Preferences Service | Shared Preferences C# project. |
| Checker FFI | Rust checker and `serde_json`. The checker uses `serde` for the shared request and result types. |
| Browser build | Local browser scripts and manifests, `apps/word/checker.mjs` and Cargo-built `writing_engine.wasm`. The runtime worker calls that packaged checker. |
| Word build | Cargo-built Wasm with the Office.js adapter; the Word server uses optional Node modules and may proxy configured account-backed features. |
| Google Docs build | Cargo-built Wasm and the checker adapter bundled into the sidebar. The optional native companion is packaged separately from the bound Apps Script. |
| Word service modules | Source matching uses the provisioned corpus and a pinned citation formatter. AI-text estimation uses installed ONNX model assets and declared runtime packages. Authorship reports depend on account configuration and report storage. |
| Windows and browser automation | Windows host behavior relies on UI Automation/native editing. The browser uses a host text command for eligible edits. The Docs native companion uses its separately configured browser debugging permission. |

Build and runtime entry points are documented in `START-HERE.md` and each integration's README. A Gmail draft correction belongs to the Browser Companion, with possible test and documentation changes beside it. The checker schema and services already provide the suggestions it consumes.
