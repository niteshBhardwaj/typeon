# Build a Grammarly-style writing assistant for Windows

Use the [step-by-step execution workflow](09-execution-workflow.md) to run the project. It assigns each of the 76 checklist items to development or verification work, orders 50 tasks by dependency, and identifies the evidence required to close each one. The [PowerShell runner](run-workflow.ps1) shows the next ready task and saves progress.

Start with the [feature-by-feature checklist](07-feature-inventory.md) to see what the design covers, where it is partial and which mechanisms are missing. Use the [Windows app test matrix](08-windows-test-matrix.md) to find the checks for Word, classic Outlook, new Outlook, Excel, PowerPoint, OneNote, messaging apps, browsers and companion surfaces.

**Current status.** The 76 checklist items include core writing, optional desktop agents, enterprise controls and engineering checks. The plan covers 40 at design level, partially specifies 31, and identifies 5 missing specifications or implementation routes. All implementation and Windows host results await evidence. Public product references were reviewed November 26, 2026.

## First milestone

In an external Windows editor, type **“We was ready.”** The badge appears without stealing focus. Its underline follows *was* through scroll and zoom. Accepting the suggestion changes the correct word to *were*, and Ctrl+Z in the editor restores it. Start with Windows 11 x64 and Notepad as a discovery target. Certify at least one real host; a synthetic Win32 test field alone cannot close the milestone.

## Build sequence

| Step | Design | Evidence to finish |
|---|---|---|
| 1 | [Floating widget and inline corrections](01-widget-and-inline-corrections.md) | Record typing focus, wrapped underline, selection, replacement and host Undo. |
| 2 | [Shared Rust checker and C# bindings](02-shared-rust-engine.md) | Use the minimal Rust DLL in step 1. Match Unicode ranges and reject stale responses in the packaged C# application. |
| 3 | [Windows host integrations](03-host-integrations.md) | Record reading, word geometry, editing and Undo separately for each editor build and field. Add Word, then the two Outlook clients. |
| 4 | [Writing features and AI](04-writing-and-ai.md) | Evaluate spelling, grammar, clarity, tone, dialects, paragraph rewrites, translation and chat in eligible hosts. |
| 5 | [Document, team and agent features](05-documents-teams-and-agents.md) | Verify Word document checks, organization policy, snippets, and selected Go companion workflows on the relevant account tiers. |
| 6 | [Performance, testing and release](06-testing-and-release.md) | Measure Windows typing overhead and animation, test accessibility, signed updates and rollback. Set up measurement during step 1. |

## Architecture and release decisions

- **Windows client.** Use C#, .NET, WinUI 3, Windows Composition, Win32 and UI Automation for tray controls, overlay windows, focus, screen geometry and host-specific editing.
- **Writing engine.** Use a Rust library with a versioned C interface, loaded from the installed application. Share pure checking rules with an optional Word companion through WebAssembly or a service.
- **Host companions.** Use Office.js where Word supplies native annotation and edit APIs. Probe browser coverage with extensions disabled first, then test the optional browser companion as a separate route.
- **Services.** Add model inference, licensed source matching, sync and organization policies behind defined interfaces. Keep local rules available during a service outage and disclose which operations require connectivity. An unlimited usage policy still needs bounded queues and resumable document jobs.
- **Release order.** Prove the first correction, then ship daily writing and preferences. Add model-backed features after quality checks. Ship Word document tools and enterprise or agent workflows separately as their dependencies pass.
- **Compatibility.** Track exact Windows build, CPU architecture, host edition, field, account tier and integration mode. Word’s list view and Outlook’s individual cards have different acceptance tests. Recheck vendor releases before claiming parity. [Grammarly for Windows](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Office on Windows](https://support.grammarly.com/hc/en-us/articles/115000271392-How-to-add-Grammarly-to-Microsoft-Office-on-Windows) · [Windows release notes](https://support.grammarly.com/hc/en-us/articles/19810879382285-Grammarly-and-Superhuman-Go-bug-resolution-updates-and-release-notes)
