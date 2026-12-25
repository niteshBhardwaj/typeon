# TypeOn readiness and improvement register

## What can ship today?

> HOLD PUBLIC RELEASE. Internal Windows x64 QA can continue. No production certificate was used, no public package was published and no customer rollout was authorized.

**Assessment date** 25 December 2026. The desktop baseline is `364b506`. Browser checks were extended in `dbaf851`. The new production check and this register are later operator tooling. This assessment does not certify future builds.

### Decisions to make first

| Decision | Recommended answer | Why it changes the work |
| --- | --- | --- |
| Who receives the first release? | A named Windows x64 pilot managed by IT | Existing scripts can install a directory. A public download also needs customer installation, discovery, upgrade and removal |
| What is promised? | Local writing desk, corrections, explicit review and tested editor versions | Universal support for every website and editor is unproven. Scope the support matrix by host and control |
| What can leave the device? | Keep automatic checks local. Require explicit consent and approved routes for connected operations | Live AI, sync and collaboration require separate quality, privacy and operations evidence |
| Who owns release risk? | Name a release lead, QA lead, privacy reviewer and support contact | Each must have authority to pause rollout and verify recovery |

### How to read this register

- **P0** blocks customer delivery for the proposed channel. A feature-specific blocker can be closed by proving the feature cannot run in the shipped configuration. Deferral alone is insufficient.
- **P1** closes a coverage gap or a support promise. Promote it to P0 if the feature is advertised, required by the pilot, or its failure can cause data loss, an unintended edit or disclosure.
- **P2** improves usability and maintainability after the applicable gates pass. These are recommendations, not confirmed defects.

A **verified** outcome is limited to its recorded environment. **Simulated** means a provider, paste or another boundary was substituted. **Open** means evidence is missing or a dependency is unavailable. **Observed** describes a reproduced condition. It does not establish frequency.

Use the [production delivery runbook](production-delivery.md) for commands and the [migration record](winui-migration.md) for dated history. No percentage-complete score is used. A missing trust or safety gate outweighs a large passing test count.

## Evidence that already exists

The following results establish a local baseline. Keep the logs and exact binary identity with each release decision. Never carry a result forward solely because the interface looks unchanged.

| Area | Evidence | Limit |
| --- | --- | --- |
| Windows | 593 tests passed on Release. No failures or skips. The previous offline build reported zero warnings and errors | Rerun on the approved revision and test the signed package independently |
| Rust | 54 checker and 3 FFI tests passed. The separate parity test passed all 1,648 native and Wasm responses | Parity does not establish language accuracy |
| Local web and services | 191 tests passed in the documented filtered offline selection across 22 files | Excludes real service, hosted editor and some packaging boundaries |
| Desktop UI | Light and dark review, Rust suggestions, navigation, draft versions, tray icon, restart, and model settings passed from the extracted kit | One development PC. UI Automation cannot prove spoken output or all device input |
| Selection | Fix priority, visual changes, Improve, two Rephrase choices, retry recovery, selected replacement and Undo passed | AI and Copy used local substitutes in the retry cases |
| Browsers | Chrome and Edge rejected a same-length change from Friday to Monday. Second-choice replacement, neighbor isolation and Undo passed on intercepted pages | The browser performed direct input. The probe excluded Windows paste |
| Distribution | All 912 kit files matched after extraction. Six damaged copies were rejected. Eight deployment checks passed across 613 application files | Temporary signer and private directory. No public trust, clean PC or administrator rollout |

### Specific user reports to keep closed locally

The user confirmed two-finger scrolling held the Translate list open on this laptop. The list has 50 language and regional choices. An earlier live Flow session confirmed the pencil opened the matching writer with contextual video suggestions. These observations are useful regressions. They do not cover all sites, hardware or target languages.

### Where to find the evidence

The build host holds `evidence/build/portable-364b506` with smoke, browser, native failure and upgrade logs. Its `upgrade/verification.json` identifies the two builds. The latest local test logs and preflight reports are in `evidence/build/production-readiness`. The tracked [gate snapshot](production-gates.json) contains a compact record without user content. Local build directories may be absent on another checkout.

## P0 / Release identity and installation

### R01. Select a release and establish publisher trust

**Observed.** The launcher and five managed assemblies report `1.0.0+364b506...`. The original payload contains five PDBs, seven unsigned product binaries and no production CMS inventory. Both deployment scripts are unsigned. A separate rehearsal removed the five symbols and verified 608 remaining files against their sources. That tree still failed ten checks.

**Owner and next action.** The release engineer selects a unique version and frozen commit. Security provisions independent code and manifest signer pins and a protected signing workflow. Keep symbols private. Verify vendor binaries, required notices and the final archive. See the [read-only check](../../../../../../../apps/windows/deployment/Test-TypeOnProduction.ps1).

**Close when** the signed distribution passes every artifact check under target Windows trust policy, the contents match the approved inventory and provenance, signing logs and archive fingerprint are attached. The current gate has only been exercised with negative and partial-success inputs. A fully trusted positive run remains open.

### R02. Prove a real installation lifecycle

**Observed.** Two different builds passed a temporary update and rollback. Both used base version 1.0.0. The upgrade test's 1.1.0 manifest label deliberately differs from the newer product metadata. That fixture passes its test inventory and fails production identity validation.

**Owner and next action.** QA and IT run first install, same-version repair, upgrade, restart, rollback and uninstall on fresh minimum and current supported Windows images. Include machine scope as administrator, normal launch without elevation, a new user, concurrent sessions, a locked file and interrupted upgrade.

**Close when** no SDK or developer runtime is required, failed updates preserve the usable installation, approved versions pass pinned Detect, and an older build reads both saved versions and exclusions. Test expired and rotated pins. The manifest verifier checks certificate validity at verification time. Maintain a usable recovery package across rotation.

### R03. Decide how users discover and update the app

**Open.** The PowerShell installer supports IT delivery. Personal distribution needs a reviewed install and removal path. Product and Windows engineering must prove launch discovery, optional start at login, update consent, signed repair and removal for each promised channel. A new user should be able to complete these tasks without opening a developer terminal. Keep direct downloads on hold until this passes.

## P0 / Privacy, permissions and recovery

### S01. Prove the local boundary

**Existing controls.** TypeOn includes exclusions, pauses, local checking, permission rechecks, redaction rules and stale-response rejection. Different features handle protected text differently. Some reject a request outright. Do not promise universal masking, password detection or support for every browser field.

**Security and QA.** Use synthetic canaries in a normal editor, password field, excluded executable and domain, signed-out work account, restricted document and unsupported control. Exercise automatic checks, shortcut, launcher, Ask, selection rewrite, Attach and Copy separately. Inspect local persistence and a controlled receiver. Revoke permission before request, while streaming and immediately before insertion.

**Close when** excluded or protected content never reaches an unauthorized destination, a late result cannot be offered for the wrong field, and a denied operation explains recovery. A paused overlay must clear on lock, sign-out and source closure. Document which operations remain manual and which continue locally.

### S02. Govern data, secrets and support evidence

**Open.** Privacy and service owners inventory prompts, selected text, glossary terms, account identifiers, drafts, version history, snippets, voice traits, reports, logs and attachments. For each, record storage, recipients, purpose, retention, deletion, export and permission changes. Cover Windows profile backups and uninstall behavior. Verify sign-out and account switching with two disposable identities.

Keep provider keys out of source, builds, logs, screenshots and support tickets. If any example key previously shared was genuine, its owner should revoke and replace it before use. Verify that a changed endpoint cannot inherit a credential. Confirm TLS, redirect handling and per-user protection. Publish customer disclosures and a support route before onboarding.

**Close when** reviewers can trace every enabled data path and demonstrate deletion or explain retained data. Support must be able to diagnose a failure using only build, host, action, elapsed time and a sanitized error code.

### S03. Prepare for incidents

The release lead assigns a responder and a distribution stop method. Rehearse a bad update, a provider outage and a wrong-field report. Verify a ticket can trigger a rollout freeze, identify affected versions, recover a prior signed package and preserve the user's work. Record elapsed recovery time. The existing tray check is insufficient evidence of incident response.

## P0 / Real editor and clipboard safety

> The highest remaining editing risk is the gap between a correct preview and a confirmed edit in the original host.

### E01. Exercise the real paste path with permission

**Observed limits.** [ComposerEdit](../../../../../../../apps/windows/WritingAssistant.Focus/ComposerEdit.cs) checks focus, current selection and clipboard sequence. A prior in-memory probe covered restoration and ownership races. Current browser tests substituted direct input. Real clipboard restoration and a single Undo on the signed build remain unverified. [PasteBackup](../../../../../../../apps/windows/WritingAssistant.Focus/PasteBackup.cs) accepts a limited set of text formats. More than six formats, unknown metadata or a nonempty item without Unicode text can allow warned paste without backup. Do not promise universal restoration.

**Owner.** Desktop QA with a disposable Windows account. Obtain permission before changing a clipboard or using a hosted draft. Use synthetic text only. Never clear a personal clipboard for this suite.

| Scenario | Required result |
| --- | --- |
| Empty or safely restorable plain text | Exactly one replacement, no host submission, expected clipboard contents restored, one Undo returns exact text and formatting |
| HTML, images or mixed formats | Respect the documented protection and warning. No silent loss. Prefer copy-only fallback when restoration is uncertain |
| New clipboard owner or locked clipboard | A newer item survives. An unsafe operation is cancelled with a usable next action |
| Host rejects or delays the edit | Preserve the preview. Distinguish no dispatch from unconfirmed dispatch. Never send a duplicate paste |
| Selection moves, same-length edit, app switch or source closure | No write to the old range or new field. No stale overlay over unrelated content |

### E02. Test each advertised host and interaction

1. In Chrome and Edge, cover separate disposable Gmail compose and Flow Create Video prompts. Verify the dot stays by the caret without blocking upload controls. Click ten times across reopen cycles. Each first click must focus TypeOn, with no flash, lost input, host submission or leftover panel.
2. In T3 Code and native editors, select only the second repeated typo after an emoji. Test Fix, Improve, both Rephrase choices, Tone and Translate. Compare exact text, selection boundaries, surrounding spaces, neighboring field, caret, formatting and a single Undo.
3. Scroll, zoom, resize and move between monitors with the card open. Switch focus during generation, then cancel or retry. Recheck Escape, keyboard navigation, hover and long previews at a small viewport.

**Close when** every declared host and control has an identified version, run log and result. Reject any wrong-target edit, lost clipboard item or unintended send. Limit unsupported hosts to a validated safe fallback.

## P1 / AI and writing quality

Treat these as launch gates for the corresponding connected features. No additional paid generation was used in this review.

### Q01. Verify model routing and live behavior

**Implemented.** ChatGPT and compatible Chat Completions profiles support saved models, a default and temporary popup choices. Groq is a preset. The compatible implementation expects an HTTPS endpoint and a supported response format. It cannot promise every model or every API.

**AI QA and provider owner.** With a separate authorized test account and quota, record the selected provider and returned model for Improve, Rephrase, all four tone presets, Shorten, Translate, Ask, initial writing and revision. Include default changes, temporary overrides, model removal, sign-out, rate limits, provider outage and delayed completion.

**Close when** the actual model label matches the serving route, overrides never change the stored default, retry is explicit, and cancellation or a late result cannot edit or replace newer work. Prove the disclosure matches the exact text and instructions sent. Validate one usable result, two distinct results, invalid output and changes to names, dates, numbers, conditions or negation. Require a safe fallback when no option passes.

### Q02. Measure response time and usefulness

Earlier Flow timings were individual observations. Benchmark cold and warm runs separately using at least 30 synthetic samples per enabled route. Capture click-to-feedback, first text, complete preview, validation, host confirmation, timeout and cancellation. Publish sample count and median and 95th percentile. Compare with the prior release on the same network and machine. Separate model latency from application rendering.

Ask bilingual reviewers to check Korean and each promoted language pair for meaning, politeness, names, quantities and dates. Have reviewers compare Professional, Diplomatic, Friendly and Direct blindly. Score the independent Rust label separately from the requested style. Require zero critical meaning reversals in the release corpus. Flag ambiguity instead of inventing a confident label.

### Q03. Improve the local engine

The [historical English test](../../../../../../../engine/evaluation/jfleg/README.md) moved 202 sentences closer to a reference and 29 farther among 747 automatic-mode test cases. The [clarity comparison](../../../../../../../engine/evaluation/README.md) changed only one of 359 ASSET test sentences. These are older, limited distance measurements. Rerun by checker hash on held-out writing. Add dialect, mixed-language, already-correct, technical and sensitive examples. Report precision, recall and false positives per 1,000 words by category. Keep changes reviewable and preserve Undo.

## P1 / Devices, access and resilience

### A01. Accessibility beyond automation

**Evidence.** UI Automation verified important control names and keyboard behavior. Earlier NVDA checks covered specific confirmations. The latest compact version lacks comprehensive spoken and physical-input evidence.

**QA with assistive technology users.** Run keyboard-only, NVDA and JAWS through first use, the tray, spelling alternatives, Show changes, both Rephrase radio rows, More, Translate, Ask, Connections and error recovery. Confirm focus order, selected state, announced progress, exactly one completion notice, Escape and focus return. At large text sizes, high contrast and reduced motion, no action or disclosure may be clipped or depend on color alone.

### A02. Physical device matrix

| Environment | What to exercise | Pass condition |
| --- | --- | --- |
| Touchpad, touch and pen | Scroll in both directions, inertial tail, tap, drag and cancel | No accidental dismissal or edit, hit targets remain reachable |
| Mixed DPI | 100%, 125%, 150% and 200%, monitor boundary, negative coordinates and docking | Pointer, inline marks, active field and card stay aligned. No white corners or hidden footer |
| RTL and IME | Arabic and Hebrew with numbers, Korean or Japanese composition, emoji and combining marks | No edit during composition, broken character, mirrored action error or shifted range |
| Remote Desktop and lock | Disconnect, reconnect, unlock, resolution change and different user session | No private preview across sessions. Restore only a verified source and permitted work |

The touchpad report is closed for one laptop. A simulated pan cannot establish physical touchscreen or pen behavior. Use the [portable probes](../../../../../../../apps/windows/deployment/Test-TypeOnHardware.ps1) and record the operator, OS, hardware and application version.

### A03. Performance and long sessions

The performance owner should run 30-minute idle tests each for active, paused and excluded states in a dedicated session. Check for repeated editor reads, CPU, private bytes, handle growth and stale marks. Run an eight-hour synthetic workload with long documents, rapid focus changes, slow storage, network loss, Explorer restart and sleep/resume.

Proposed pilot goals are zero wrong-target edits, zero idle rereads in the isolated stable-field probe, no unbounded growth, visible local feedback within 150 ms at p95 and no UI freeze during provider waits. Agree on hardware and a baseline before treating these targets as release criteria.

## P1 / Optional integrations and services

Each row is a separate launch decision. Do not infer that a Windows pass proves a browser extension, hosted add-in or online service is ready.

### Host integrations

| Surface | Evidence and outstanding work | Owner and exit test |
| --- | --- | --- |
| [Browser companion](../../../../../../../apps/browser/README.md) | Chrome and Edge previously exercised opt-in and revocation. The Firefox toolbar flow has incomplete evidence | Extension team tests a fresh store-equivalent package. Deny, allow, reload, revoke and exclude. Check exact origin and port, no duplicate desktop marks and no residual scripts |
| [Word](../../../../../../../apps/word/README.md) | Earlier desktop checks covered formatting, tracking and protected controls. Word Online and enterprise restrictions are open | Office team tests tenant deployment, protected content, comments, annotations, coauthor changes and Undo. Require fail-closed behavior without a supported sensitivity reader |
| [Google Docs](../../../../../../../apps/google-docs/README.md) | Authorization for the private script was blocked. A live editing workflow is unverified | Workspace administrator approves least-privilege access in a test tenant. Validate tab identity, stale edits, document permissions, exact replacement and Undo. Never bypass consent |

### Connected products

**C01. Accounts and collaboration.** The [preference service](../../../../../../../services/preferences-sync/README.md) documents one instance with durable private storage. Prove production TLS, key provisioning, tenant isolation, access revocation, backup restore, retention, account switch and offline recovery. Test competing snippet edits and preserve the local version on conflict. With managed policy, test blocked deployment, stale policy, group restrictions, exclusions and origin mismatches after restart.

**C02. Connectors and reports.** Use test tenants and synthetic attachments for mailbox, connector, shared draft, personal voice and authorship flows. Check exactly what was submitted, revoke during a request, switch accounts and verify deletion and report expiry. Validate report access as recipient and unrelated user. Confirm an attachment removal is visible before sending.

**C03. Content services.** The [AI-text estimate](../../../../../../../services/ai-text/README.md) is a preview disabled by default. Keep it disabled without model verification, error analysis and clear limitations. [Source matching](../../../../../../../services/source-matches/README.md) requires an authorized corpus, redistribution review, attribution and transparent coverage. Never describe either score as proof of misconduct.

**Exit rule.** Each service owner supplies a tested environment, release version, monitoring, recovery exercise and customer-facing data notice. If unavailable, enforce exclusion and verify it on the actual package.

## Improvement roadmap and handoff

### P2. Improve the experience in small, measurable steps

| Opportunity | Recommended change | Proof of improvement |
| --- | --- | --- |
| Understand edits | Group nearby edits, explain grammar versus clarity, preserve clean preview and optional diff | Users can identify the replaced phrase and undo it without help |
| Rephrase quality | Suppress cosmetic duplicates, preserve the last choice on a retry and explain when only one valid option remains | Blind review finds different sentence structures without changed meaning or extra hidden requests |
| Long or small layouts | Keep actions visible, allow full context, remember comparison preference per session | Complete a long review at 1024 by 576 and large text without hidden actions |
| Suggestions and language | Add searchable language selection, keyboard filtering and clear detected-source recovery | Find a language without losing focus, scrolling the host or triggering an unwanted request |
| Draft continuity | Preserve unfinished Ask text across Connections and offer a deliberate shared-snippet conflict merge | Sign-in cancellation and concurrent edits cause no silent loss or cross-account restore |
| Supportability | Provide a local, previewable diagnostic export with version, routing category and timings only | Support can classify a failure without pasted draft text, tokens, paths or page URLs |

These are proposed changes. Recheck the current behavior before opening a defect. Use the agreed design approval process before changing visible controls. Keep the successful compact layout, explicit replacement, clipboard notices and one-step Undo as regression cases.

### Recommended execution order

1. **Product and release.** Decide audience, supported hosts, enabled features and support channel. Assign individuals, register an approved release ID, pin toolchains and automate the package checks in CI.
2. **Security and QA.** Complete R01-R03 and S01-S03. Produce signed bytes. Record independent review of dependencies, legal notices and data handling. Test the actual install and rollback on clean systems.
3. **Host and feature owners.** Complete E01-E02 and the Q, A and C checks applicable to the pilot. Block unsupported operations at runtime. Run the signed candidate through the pilot in the delivery guide.
4. **Release owner.** Attach a decision for every open ID with owner, deadline, artifact hash, evidence link and residual risk. Record the fallback package. Publish only after sign-off. Reopen affected items whenever the provider, host, engine, security policy or package changes.

The next decision is whether to fund a managed pilot or a public installer first. Both routes need a production signing identity and a clean Windows environment.
