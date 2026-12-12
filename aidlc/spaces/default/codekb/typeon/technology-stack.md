# Technology Stack

| Area | Repository configuration |
| --- | --- |
| Windows | C# and XAML, .NET 10 with Windows target `net10.0-windows10.0.19041.0` and x64 solution configuration. Windows App SDK `1.8.260921001`, Windows SDK Build Tools `10.0.26100.9457` and Interop.UIAutomationClient `10.19041.0`. |
| Shared analysis | Rust edition 2024, Cargo resolver 3, `checker` and `checker-ffi` both at `0.1.0`. Lockfile records serde `1.0.229` and serde_json `1.0.154`. |
| Browser | Plain JavaScript modules, WebExtensions Manifest V3, optional per-site permissions, browser-managed storage, DOM ranges and Wasm. The package scripts produce Chromium and Firefox variants. |
| Document add-ins | Office.js Word task pane, Google Apps Script V8 sidebar and optional Chrome/Edge native extension, with a Rust Wasm build. |
| Account services | ASP.NET Core minimal APIs on .NET 10 and shared C# contract types. |
| Word service modules | JavaScript ESM. Citation formatting declares citeproc `2.4.63`. Optional AI-text estimation declares onnxruntime-node `1.23.2`, @huggingface/tokenizers `0.2.0` and eld `2.1.1`. |
| Verification | MSTest `4.0.2`, Microsoft.NET.Test.Sdk `18.0.1`, Rust tests, Node `node:test` and PowerShell scripts. |

Versions above describe this checkout's manifests and lockfile.
