## Developer Code Scan Results

### Scan Coverage

- **Analyzed deeply**
  - `apps/browser/`
  - `apps/word/checker.mjs`
  - `engine/crates/checker-ffi/include/writing_engine.h`
- **Skimmed only**
  - `apps/windows/` desktop solution, host adapters, test editor, release scripts and checks
  - `apps/word/` Office add-in and development server
  - `apps/google-docs/` Apps Script sidebar and optional native-edit companion
  - `engine/` Rust engine manifests, contracts and test entry points beyond the header
  - `shared/preferences/`, `services/`, `fixtures/`, `docs/desktop-build-plan/` and `START-HERE.md`
- **Left out**
  - Generated `bin/`, `obj/`, `dist/`, `dist-native/`, `engine/target/` and dependencies
  - Machine-local test output, `docs/desktop-build-plan/.workflow/`, `evidence/` and local model files
  - AI-DLC installation, project records and caches

### Packages Found

- Windows desktop and libraries, C# and XAML. The tray app manages proofreading, document and selection workflows, and overlays. Focus handles host boundaries, Badge handles overlay placement, and Engine wraps checking and optional writing features.
- Rust Checker and Checker FFI, Cargo crates. The rules produce revision-tagged suggestions with UTF-16 ranges. The wrapper exposes a versioned C ABI and Wasm.
- Browser Companion, WebExtensions JavaScript. An opt-in top-frame content script uses the packaged checker and validates host-specific edits.
- Word Add-in and Google Docs Add-in, JavaScript, Office.js and Apps Script. Both use the Rust Wasm checker and host adapters for applying corrections.
- Shared Preferences and Preferences Service, C# shared models and an ASP.NET Core API. The service handles preferences and other account-backed writing features.
- Word Support Services, JavaScript modules for authorized source matching and citations, Authorship reports and optional AI-text estimation.
- Test Editor, automated suites, QA harnesses and release scripts.

### Build System

- **Type** — .NET/MSBuild, Cargo, PowerShell packaging and Node.js tooling.
- **Config Files** — `apps/windows/TypeOn.slnx`, `apps/windows/Directory.Build.props`, project files, `engine/Cargo.toml` and `Cargo.lock`, browser and Office manifests, Google Apps Script manifest, and service package manifests.
- **Build Dependencies** — Windows Engine builds the x64 DLL via Cargo. The three companion builds use the shared Wasm wrapper, with the Google Docs build packing the Apps Script bundle. The preferences service and Windows code reference Shared Preferences. Word optionally loads the Node service modules.

### APIs Discovered

- Five C ABI entry points for discovery, handle lifecycle, analysis and output release, plus two Wasm allocator functions. The UTF-8 JSON contract carries snapshot and preferences identifiers and returns UTF-16 half-open spans.
- Browser `typeon-check` request/reply through extension runtime messaging, with sender scope, revision and managed-policy checks.
- Host adapters for Office.js, Apps Script and the optional paired Docs extension, as well as Windows focus, selection and native edit operations.
- Account-scoped preferences, policy, draft, generation, knowledge, progress, snippets and workspace routes in `services/preferences-sync/`. Word's Node server also exposes optional report, inference-estimate and source-library features.

### Frameworks & Libraries

- Windows targets `net10.0-windows10.0.19041.0` on x64. The executable uses Windows App SDK `1.8.260921001`. Shared Preferences and the account service target `net10.0`.
- Rust edition 2024, locked `serde` 1.0.229 and `serde_json` 1.0.154. The bridge builds for Windows MSVC and `wasm32-unknown-unknown`.
- Browser Manifest V3, Office.js, Apps Script V8 and native DOM APIs. The browser extension has no package manifest or application server.
- Node modules use vendored citation styles with citeproc, and the AI-text estimate service declares a local ONNX runtime and tokenizer.

### Test Coverage

- **Test Directories** — `apps/windows/WritingAssistant.Tests/`, Rust crate unit tests, adjacent JavaScript `*.test.mjs` suites, shared `fixtures/`, and isolated manual QA documented in the build plan.
- **Test Frameworks** — MSTest, Rust built-in tests and Node `node:test`, including mock browser DOM and a packaged Wasm smoke test.
- **Coverage Config** — No repo-wide coverage invocation or threshold was found in the checked manifests and quickstart. The baseline does not report a coverage percentage.
- The conductor observed a clean x64 Release build, 270 Windows tests and 18 Rust tests passing, and passing JavaScript suites. This scan used source and configuration reads.

### Code Quality Indicators

- **Linting** — No root JavaScript lint or format configuration surfaced in the bounded inventory. The checked browser source is directly packaged.
- **CI/CD** — Local PowerShell build, packaging, deployment and verification scripts are present. The tracked pipeline search returned no CI workflow among the conventional roots checked.
- **Documentation** — Integration readmes explain concrete entry points, supported paths, setup and fallback behavior. The consolidated plan distinguishes automated results and remaining live qualification.

### Technical Debt Signals

- Gmail and Slack rely on host-provided page markers, and generic native replacement depends on a browser-provided text edit command. Host behavior and Undo need real-browser evidence before support is claimed.
- Gmail is currently explicit and copy-only. A native action would touch both range eligibility and post-selection validation, which currently takes a fresh capture without the manual request.
- The combined browser policy and content-script files each combine several concerns. The existing test suite provides a precise seam for this change without requiring a broader refactor.

## Handoff Summary

- **Intent-relevant finding** — [Browser policy](../../../../../../../apps/browser/policy.js#L309) deliberately denies native editing for a snapshot with a host. [Native application](../../../../../../../apps/browser/content.js#L250) independently recaptures after selecting the range and during safe selection restoration without passing the explicit Gmail snapshot. A Gmail-only extension must account for both checks.
- **Risks / follow-up** — Carry the explicit request only within the same compose identity and active review. Preserve policy, UTF-16 occurrence, formatting and copy fallbacks. Verify one native Undo in a disposable unsent Gmail draft before claiming support. The implementation target awaits a decision.
