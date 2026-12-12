# Code Structure

| Path | File roles and entry points |
| --- | --- |
| `apps/windows/WritingAssistant/` | XAML and application presenters. `App.xaml.cs` starts the application, and `MainWindow.xaml.cs` wires the focus monitor and paragraph queue. |
| `apps/windows/WritingAssistant.{Focus,Badge,Engine}/` | Host-adapter libraries, overlay views and positioning, and checker, draft and account feature clients. |
| `apps/browser/` | `popup.*` and `sites.mjs` handle opt-in and script registration. `content.js` owns the review lifecycle and edits. `policy.js` owns eligibility, draft scope, redaction and ranges. `background.mjs` serves check messages. `manifest.json` and `managed-policy.json` configure the extension. `policy.test.mjs` tests these boundaries. |
| `apps/word/` | `taskpane.mjs` handles Office init and review, `word-adapter.mjs` handles Word ranges, and `checker-worker.mjs` and `checker.mjs` load the shared engine. `serve.mjs` hosts the HTTPS development surface and optional Word features. |
| `apps/google-docs/` | `Code.gs` binds the document menu and checks selections, `Sidebar.html` and `review.mjs` present review, and `native/` owns the optional paired edit extension. |
| `engine/crates/` | `checker/` holds analysis rules and typed inputs and outputs. `checker-ffi/` exports the bridge and byte lifecycle. |
| `shared/preferences/` and `services/` | Shared C# settings, policy and account contracts. The .NET service maps routes to storage and account-scoped operations. Node modules supply Word features. |
| `fixtures/`, `apps/windows/qa/` and `apps/windows/deployment/` | Regression inputs, real-host checks and packaging scripts. |

In the first implementation area, capture and validation are concentrated in `apps/browser/policy.js`. `apps/browser/content.js` owns asynchronous revisions, Shadow DOM card actions and native edit application. Those touchpoints and their nearby test file provide a bounded change surface.
