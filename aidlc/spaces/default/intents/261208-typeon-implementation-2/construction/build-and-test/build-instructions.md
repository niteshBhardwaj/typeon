# Build Instructions

Use PowerShell from the repository root with Node.js, the .NET 10 SDK, and Rust with native x64 MSVC and `wasm32-unknown-unknown` targets. The existing add-in test packages and Node dependencies are required for the full JavaScript suite. The Gmail change introduces no new dependency.

```powershell
.\apps\browser\build.ps1 -Offline
dotnet build .\apps\windows\TypeOn.slnx -c Release -p:Platform=x64 --no-restore --nologo
```

The browser build creates `apps/browser/dist/chromium/` and `apps/browser/dist/firefox/`. Check that both have `manifest.json`, `writing_engine.wasm`, `content.js`, and `policy.js`. The Windows build should exit successfully and produce the x64 Release app.

If the browser build reports a missing Wasm target, confirm `rustup target list --installed` includes `wasm32-unknown-unknown`. An offline build also requires cached Cargo dependencies. For a fresh checkout, use the add-in build and dependency commands in `START-HERE.md` before running the JavaScript suites. If a Windows package is missing, run the solution build with restore enabled.

The [focused browser test instructions](../code-generation/unit-test-instructions.md) identify the native editing and permissions checks.
