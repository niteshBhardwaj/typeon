# API Documentation

## Shared Checker Contracts

The Rust bridge exposes `checker_abi_version`, `checker_create`, `checker_analyze`, `checker_bytes_free` and `checker_destroy`. Native analysis accepts a live handle, UTF-8 JSON bytes and an output slot. The caller owns the request buffer during the call. The bridge transfers the output buffer on success. The Wasm adapter also uses `checker_wasm_allocate` and `checker_wasm_release`. The checked interface version is 1.

An analysis request carries `schemaVersion`, `editorId`, `paragraphId`, `revision`, `locale`, `text` and `preferencesVersion`, with optional analysis settings. A suggestion carries an occurrence and rule ID, original text, replacement options and start/end UTF-16 indices. Hosts revalidate identity and current text before applying it.

## Browser Companion Interfaces

| Interface | Input and result |
| --- | --- |
| Extension runtime `typeon-check` | Content sends `revision`, masked `text` and a `policyKey`. Background checks top-frame sender and current policy, accepts at most 4,096 UTF-16 units, and returns an analysis or null. No HTTP service participates. |
| `reviewScope` and `capture` | Validate site settings and live editor. For Gmail, capture requires the same explicitly requested draft scope. The snapshot keeps line text and DOM runs in the tab. |
| `sameSnapshot` and `nativeEditRange` | Check scope, text and run identity. The range helper permits an eligible replacement inside one generic editable text run while rejecting host-tagged snapshots, protected destinations and unsupported native edits. |

## Host and Service Interfaces

- Word uses Office.js selection, paragraph and replacement operations through `WordAdapter`. Apps Script exposes correction preparation and verification calls for the selected Google Docs text, with the optional paired extension delivering a native edit.
- The ASP.NET Core service registers `POST /v1/preferences` and groups for managed policy, style guides, knowledge, progress, snippets, drafts and workspace features. The inference capability, grant, submit and cancel routes are under `/v1/inference/{account}`. `Program.cs` and endpoint modules define endpoint-specific access and errors.
- The Word server can expose report operations under `/api/authorship/reports`, AI-text configuration/access/estimate under `/api/ai-text/`, and optional managed policy, knowledge, guide and source-library features. Those services depend on configured origins, authorized account capabilities or corpus as appropriate.
