# 6. Measure responsiveness and release safely

[Build plan](README.md) · Previous: [Document, team, and agent features](05-documents-teams-and-agents.md) · Next: [Desktop feature inventory](07-feature-inventory.md)

Begin this checklist with the first widget. The numbers below are **initial engineering targets**, measured on named reference hardware. They are not measured performance results.

## 1. Instrument the actual user path

Timestamp focus change, snapshots, local engine start/end, first underline presented, card input, first frame, accept dispatch and host confirmation. Use a monotonic clock within each process and correlate operations by ID. Log durations, counts, versions and error classes. Keep document text, prompts, names, titles and clipboard contents out of default telemetry.

| Measure | Proposed beta target | Method |
|---|---|---|
| Typing overhead | At the 95th percentile, assistant-on adds ≤5 ms to host key-to-visible-glyph latency over assistant-off on the same workload. | Alternate on/off runs on the same device, host, power setting, display and text. Use high-speed video or host instrumentation with a documented measurement resolution. |
| Local correction | 95% of local marks appear within 250 ms of the last edit on a warm session and a typical paragraph. | Include debounce, host reads, range conversion and drawing. Report cold start, long paragraphs, host timeouts and remote generation separately. |
| Badge to review card | 95% of clicks show the first useful frame within 100 ms when warm. | Measure click to visible content. App launch and AI response are different measurements. |
| Animation pacing | On a 60 Hz reference display the frame budget is 16.7 ms. Target fewer than 1% missed presentation intervals during a scripted card animation. | Profile compositor presentation under simultaneous typing and checking. Repeat on 120 Hz hardware, reporting the 8.3 ms interval separately. |
| Idle and resource use | Suggested target below 1% of one CPU core averaged over a five-minute idle period, with no recurring text reads while paused. | Test idle, blocked host, browser scrolling, a 100-page synthetic document and host closure. Record working set, peak memory, wakeups and energy. |
| Correctness of apply | Zero wrong-field, stale or duplicate edits in the release suite. Native Undo restores the original span and surrounding formatting for every route marked supported. | Race a delayed reply against a focus switch, repeated click, undo, paragraph deletion, and remote collaborator edit. |

Use Windows Performance Recorder/Analyzer or Visual Studio performance tools. Animate compositor-friendly properties such as opacity and translation. Keep costly text checks off the UI thread. Disable decorative motion when reduced motion is enabled. If animation stalls, distinguish an expensive host query, layout work and GPU composition before changing languages or frameworks. [Windows Composition animations](https://learn.microsoft.com/en-us/windows/apps/develop/composition/composition-animation)

## 2. Automate the regression suite

1. **Every commit.** Run Rust unit/fixture tests, native binding smoke tests on each targeted Windows architecture, snapshot mapping for Unicode and line endings, state-machine tests for stale results, and ABI compatibility checks.
2. **Every integration change.** Launch the synthetic external host and exercise mouse and keyboard flows. Change text after computing a suggestion, switch to another draft, accept twice, kill the host mid-edit, deny permission and reopen. Check stale overlay cleanup.
3. **Every beta.** Run actual supported hosts on their recorded builds. Cover light/dark, high contrast, reduced motion, mixed DPI, multiple screens, maximized/full-screen windows, Windows virtual desktops, zoom, wrapped RTL, and IME composition. Defer edits while composition is active; where composition cannot be determined reliably, use explicit review on committed text.
4. **Accessibility.** Reach every action by keyboard, expose control labels and issue categories, and restore typing focus on close. Test NVDA and JAWS on Windows, including Escape and focus restoration after applying an edit. Verify the passive badge does not repeatedly announce itself while typing. Test customizable shortcuts for collisions. [Grammarly keyboard navigation](https://support.grammarly.com/hc/en-us/articles/24059143083277-Can-I-use-my-keyboard-to-navigate-Grammarly-for-Windows-and-Mac) · [Screen readers](https://support.grammarly.com/hc/en-us/articles/26521773751821-Can-I-use-screen-readers-with-Grammarly-for-Windows-and-Mac)
5. **Offline and load.** Disconnect during generation or source matching, simulate a rate-limited provider, and retry an accept whose response was lost. Test a document of 100+ pages, one exceptionally long paragraph, and multiple open documents. Queue work by priority and bound memory. Report partial completion and allow cancellation.
6. **Data boundaries.** Inspect a controlled test receiver with synthetic inputs. Focus a password field, an excluded app/site, a shared computer account, and a revoked connector. Assert no disallowed text is read, stored or transmitted. Verify that previously authorized requests cannot render results into a newly excluded target. Confirm report expiry and deletion.

## 3. Evaluate language quality before enabling a feature

Create a held-out, licensed or consented corpus by language, dialect, genre and category. Include already-correct prose and examples where an edit would change meaning. Two reviewers can label disputed cases and record the intended rule or multiple acceptable variants.

| Feature | Decision criterion |
|---|---|
| Spelling and grammar | Track precision, recall and false positives per 1,000 words by category. An example initial target is ≥95% precision for high-confidence automatic underlines in a representative held-out set. Record sample size and uncertainty. |
| Clarity, tone, rewrites | Use blinded human comparisons for meaning preservation, voice, improvement and unnecessary edits. Treat factual changes to names, dates or quantities as release blockers for the relevant operation. |
| Translation | Bilingual reviewers score adequacy, terminology, style and fidelity by language pair. Publish tested pairs and flag gaps. |
| Originality and AI estimates | Measure source retrieval/alignment separately from classifier false positives. Label coverage and uncertainty. Withhold unsupported scores and unevaluated language groups. |
| Agents and team policy | Verify tenant isolation, source attribution, permissions, preview/confirm of external actions and reproducible policy rollout. |

Keep quality dashboards separate from service health. A successful model response can still contain a poor correction. Run the same evaluation after model, prompt, lexicon, or rule-pack changes.

## 4. Package, update and recover

- **Windows.** Build the native shell and matching Rust DLL per supported CPU architecture. Package using a signed MSIX or another chosen signed installer. Test clean install, autostart preference, uninstall and upgrade on a clean account. Verify the embedded engine is the expected signed release. [MSIX signing](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)
- **Signed updates.** Verify signed updates before installation, stage rollouts, migrate settings transactionally, and retain a known-good app/rule pack. Disable a failing adapter or model version independently. Exercise rollback on a real prior-version install containing user settings and a dictionary. Track crash rate, stale-result drops, adapter failures and correction latency by version.
- **Service operations.** Set concurrency and cost budgets, alert on growing latency and partial scans, and expose provider outages. Users may have unrestricted product usage while individual requests still need bounded memory, timeouts and scheduling. Keep local work usable during a remote outage.

## 5. Record a release decision

For each target record **build, OS, CPU, host/version/field, tested capability, input fixture, expected result, actual result, performance trace, owner, date**. Classify coverage as verified, limited, unavailable, or untested. Publish the tested scope in release notes. A working fixture, mock service or successful compile cannot certify behavior in a customer’s editor.

Ship when every advertised path has a passing entry, performance targets are met or explicitly revised with measured evidence, exclusions prevent capture, and recovery from a bad update has been demonstrated. Add the next host, language or agent as a new verified row.

## 6. Compatibility and evidence

Use Windows 11 x64 as the initial test lane. For a Windows 10 compatibility claim, exercise the actual declared minimum Windows build with the chosen Windows App SDK, C# runtime and installer dependencies. Grammarly lists Windows 10 version 1903 as a reference minimum and documents x86 and x64 per-user installers. Treat Windows 10, x86 and ARM64 as separate eligibility decisions for your product. Record the running process architecture and any emulation separately from the OS architecture. [Reference system requirements](https://support.grammarly.com/hc/en-us/articles/4412835748877-What-are-the-system-requirements-for-Grammarly-for-Windows-and-Grammarly-for-Mac) · [Windows deployment guide](https://support.grammarly.com/hc/en-us/articles/4422076438029-How-to-deploy-Grammarly-for-Windows)

For every matrix result record the feature ID, test date, product and host build/channel, OS build, CPU, field and document type, account tier and policy, native or companion integration, expected and actual result, and an evidence link. Test both enabled and restricted accounts for gated features. Keep the official Grammarly reference observation separate from your own app result. A successful Word test cannot certify Outlook, another Word channel, or the browser edition. [Windows test matrix](08-windows-test-matrix.md)
