# Windows implementation workflow

Start with [the first correction](01-widget-and-inline-corrections.md). The first product milestone ends when a writer types “We was ready.” in an external Windows editor, accepts “were,” and restores the original with Ctrl+Z. The task rows below are also the input to the [PowerShell runner](run-workflow.ps1). Edit the rows here when the plan changes.

## Run one step at a time

Open PowerShell in this plan folder. These first three commands work before an application repository exists.

```powershell
.\run-workflow.ps1 Status
.\run-workflow.ps1 Next
.\run-workflow.ps1 Run
```

**Next** displays the active task or the first ready task in table order. **Run** starts or resumes it. The baseline task runs its check and closes automatically. Other tasks display the work and stay active while someone implements or tests them. **Show** accepts a task ID and displays its instructions without changing progress. **Status** shows every task and its state.

To finish a task, supply the actual report, recording or test log created while doing it. For tasks with build checks, also pass the application repository. For example, after preparing a real development environment for TASK-02:

```powershell
.\run-workflow.ps1 Run -Id TASK-02
.\run-workflow.ps1 Finish -Id TASK-02 -Evidence '.\evidence\TASK-02-environment.txt'
.\run-workflow.ps1 Next
```

For a task that checks product code, use your actual repository path. The runner sets the working directory there when it calls the build tools.

```powershell
.\run-workflow.ps1 Finish -Id TASK-03 -ProjectRoot 'C:\src\writing-assistant' -Evidence 'C:\src\writing-assistant\evidence\TASK-03-smoke.txt'
```

To record an obstacle, use **Block** with a reason. **Next** can still select an independent task whose prerequisites passed. When the obstacle clears, run the blocked task by ID to reactivate it. Completed prerequisites are required even when selecting a task explicitly.

```powershell
.\run-workflow.ps1 Block -Id TASK-13 -Reason 'New Outlook test account is unavailable'
.\run-workflow.ps1 Next
.\run-workflow.ps1 Run -Id TASK-13
```

Progress is saved in `.workflow/progress.json` beside the runner. Use `-StateDir` consistently for a separate implementation or rehearsal. A failed check leaves the task open. The runner records the evidence path and its SHA-256 digest. Keep evidence files with the project. A feature’s checkbox in the [inventory](07-feature-inventory.md) closes only after its assigned [Windows host tests](08-windows-test-matrix.md) have evidence.

## Release scope

The Windows release excludes classic Outlook, new Outlook and Outlook web. Record TASK-12 and TASK-13 as **Skipped** with `Skip -Id <task> -Reason <scope decision>`. Their original host checks remain in the plan and audit for traceability. The active dependencies and acceptance checks below cover the remaining Windows surfaces. TASK-29 still covers drafting and brainstorming outside mail. TASK-40 uses Word’s read-only **Viewing** mode and retains account reporting. Word’s native **Read Mode** is deferred. TASK-49 retains non-Outlook cues and supported label surfaces.

The release also excludes enterprise sign-in, centrally managed installation and policy delivery, and managed Word sensitivity-label qualification. TASK-41 and TASK-43 are **Skipped** for this release. Their implementation, test records, and original acceptance criteria remain available. The local browser exclusion and redaction checks continue under TASK-42. TASK-47 and TASK-48 certify the supported internal library and review-queue connector, and TASK-49 records the verified local mail route and any unavailable live integration. The audit retains external-provider and managed checks as coverage gaps.

TASK-17 closes for the tested Scrivener, Teams, Slack, and WhatsApp fields and documented fallbacks. Teams replies and Slack threads remain unverified. iA Writer and Discord are outside this certification pass. The original host assignments remain in the inventory and matrix.

TASK-25 closes for the development-signed QA package and verified deployment on a second Windows PC. TASK-44 closes for the tested core Windows QA scope. Trusted publisher signing, validation of the signed update path, and signed-candidate host and accessibility checks remain open for public distribution.

TASK-50 closes after reconciling the evidence for every assigned check and publishing the remaining gaps. The live reference comparison is unverified in this pass. A parity claim still requires matched checks on the same fixtures, hosts, builds, and eligible plans.

## How to read the tasks

**After** lists actual dependencies. Among ready tasks, follow table order by default. Use **Run -Id** to take a ready independent branch. **Owner** names the role responsible; one person can perform several roles. **Check** describes what Finish executes. Every non-baseline task also requires a nonempty evidence file and a human assessment of the acceptance condition.

| Check | Executed operation |
|---|---|
| scope | Validate the task graph, feature mapping and Windows matrix; save the baseline report. |
| tools | Check for a .NET SDK, Cargo, and rustc that can actually run. Record Visual Studio C++ tools and the Windows SDK in the environment report. |
| rust | Run the Rust workspace tests from engine/Cargo.toml. |
| windows | Build and run the Windows solution’s tests. Require a TRX result with at least one passing test; a run that discovers zero tests leaves the task open. |
| both | Run the Rust workspace tests, build the release checker DLL, then build and test the Windows solution. |
| manual | Review the specified external-app observation, quality report or signed package and attach evidence. |

Use one Windows solution at the top of `apps/windows` for these checks, with its test projects included. TASK-03 adds the first real smoke test. A passing build alone cannot certify UI behavior, editing quality, host support or deployment. For a host probe, record a measured limitation and the actual fallback. For a release, claim only capabilities with evidence. The optional Go work is independent of the core desktop release.

## 1. From an empty workspace to an undoable correction

Design: [Windows UI](01-widget-and-inline-corrections.md) and [Rust interface](02-shared-rust-engine.md).

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-01 | Verify the planning baseline | - | Release | scope | - | Compare the feature inventory, host assignments and task dependencies. | Generated baseline report identifies every feature and assigned surface, with no unowned feature or unreachable task. |
| TASK-02 | Prepare a Windows development machine | TASK-01 | Windows | tools | - | Select a product repository and record Windows build, CPU, .NET SDK, Rust MSVC toolchain, Visual Studio C++ tools and Windows SDK. | Environment report identifies usable tool versions, the product path and a real editor available for the demo. |
| TASK-03 | Create the app, checker and fixture projects | TASK-02 | Windows + Rust | both | W01 | Create a WinUI shell, notification-area entry, external text-field fixture and checker DLL. Add a C# integration smoke test for the versioned Rust interface. | A clean build loads the packaged DLL, checks its version and round-trips a fixture. Attach the build log and smoke-test result. |
| TASK-04 | Identify an editable field safely | TASK-03 | Windows | windows | W12 W13 | Track focus through UI Automation on a worker. Reject excluded, protected and self-owned fields before reading text. | A synthetic test report shows focus moving between two drafts; blocked and password fields produce no read event. |
| TASK-05 | Show the nonactivating badge | TASK-04 | Windows UI | windows | W03 W04 | Create the passive badge, track the host bounds, and persist a user-selected anchor. | Recording shows continuous typing while the badge appears, moves and disappears with the correct field. |
| TASK-06 | Return one revision-safe Rust suggestion | TASK-03 | Rust | rust | L02 | Detect the demo agreement error and return its original text, UTF-16 span and revision. Queue work off the UI thread. | Unit tests cover a repeated occurrence, an emoji before the error, and rejection of a stale result. |
| TASK-07 | Draw and update an inline underline | TASK-05 TASK-06 | Windows UI | both | W05 W14 | Convert the flagged range into visible rectangles and paint a click-through overlay. Keep card animation independent of underline position. | Recording and geometry tests cover wrapping, scrolling, zoom and moving between displays. A missing range hides the mark. |
| TASK-08 | Review, apply or dismiss one edit | TASK-07 | Windows | both | W06 W10 | Open a card by badge or keyboard. Verify target, revision and surrounding text, apply exactly once via a supported host route, then restore focus. | Tests plus a recording show Accept, Dismiss, native Undo, a double click, and a switch to a different draft with no wrong-target edit. |
| TASK-09 | Demonstrate the first correction in a real editor | TASK-08 | Host QA | manual | W03 W05 W06 | Run the complete sentence exercise in the installed Notepad build or another identified external Windows editor with a working editing route. | Record host/build/field, before and after text, scrolling, focus and Ctrl+Z. A fixture-only or copy-only demo keeps this milestone open. |

## 2. Certify Windows editing surfaces

Design: [host adapters](03-host-integrations.md). Apply each test to the exact field, host version and integration mode listed in the [matrix](08-windows-test-matrix.md).

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-10 | Finish review controls and exclusion settings | TASK-09 | Windows UI | windows | W03 W04 W06 W09 W10 W12 W13 | Add the edge tab, review panel, keyboard navigation, one-hour pause and persistent app exclusions. | Keyboard and focus traces cover open, dismiss, collapse and return; blocked drafts remain unread after restart. |
| TASK-11 | Implement Word list review and annotations | TASK-09 | Word integration | manual | W05 W06 W07 | Build the Word adapter, single-owner routing, document list and checked range edit. Detect annotation availability. | Word evidence covers two document windows, tracked changes, the long-document scope, single native Undo and an unavailable-annotation fallback. |
| TASK-12 | Certify classic Outlook | TASK-10 | Host QA | manual | W06 W08 | Test subject, inline reply, popped-out composer, incoming mail and the draggable single-card UI. | A classic Outlook report shows selected text, signatures and recipients remain intact; accepting a suggestion never sends mail. |
| TASK-13 | Certify new Outlook independently | TASK-10 | Host QA | manual | W06 W08 | Repeat composed-field tests in new Outlook, including a long rewrite and switching drafts mid-operation. | A separate new Outlook report records formatting, stale-edit handling, Undo and its supported fields. |
| TASK-14 | Certify PowerPoint | TASK-10 | Host QA | manual | W05 W08 | Test an editable text shape and speaker notes separately at two zoom levels; move the shape and change slides. | Report shows correct alignment and editing or a measured fallback per field. |
| TASK-15 | Certify Excel | TASK-10 | Host QA | manual | W05 W08 | Test a prose cell in edit mode and the formula bar separately, with formulas and adjacent selected cells as controls. | Workbook evidence shows only the intended prose changes. Formulas, values and neighboring cells remain intact. |
| TASK-16 | Certify OneNote | TASK-10 | Host QA | manual | W05 W08 | Exercise separate page containers, lists and switching pages with an open card. | Report documents editing, formatting, overlay cleanup and Undo for each tested field. |
| TASK-17 | Test long-form and messaging editors | TASK-10 | Host QA | manual | W05 W06 W07 | Probe the in-scope fields in Scrivener, Teams, Slack and WhatsApp. Record the host, field, build and observed fallback. | Four host reports cover list navigation or draft switching as applicable. Record Teams replies and Slack threads as unverified and iA Writer and Discord as skipped for this pass. |
| TASK-18 | Distinguish desktop and browser coverage | TASK-10 | Browser integration | manual | W05 W07 W12 W13 | Run Chrome, Edge and Firefox with extensions disabled first. Repeat eligible tests with the companion active, including exclusions, tab changes and long-form sites. | Results identify native, delegated or unavailable behavior by browser and site; no duplicate marks or reads on protected fields. |

## 3. Deliver everyday writing and the first desktop release

Design: [writing features](04-writing-and-ai.md) and [Windows release criteria](06-testing-and-release.md).

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-19 | Build production English correctness checks | TASK-06 | Language + Rust | rust | L01 L02 L03 | Replace the demo rule with evaluated spelling, ranked alternatives, grammar and punctuation. Include clean prose and proper names. | Held-out evaluation reports false positives, precision and recall per category alongside deterministic regressions. |
| TASK-20 | Add dictionary, dialects and preferences | TASK-10 TASK-19 | Windows + Rust | both | L10 L11 L12 | Implement personal terms, five English dialects, category switches, persistence and account synchronization. | Tests cover add/remove, account switch, reboot and conflicting offline changes on two Windows devices. |
| TASK-21 | Add clarity, vocabulary, fluency and consistency | TASK-19 TASK-11 | Language | rust | L04 L05 L06 L15 | Implement sentence alternatives and document-level consistency with the portion reviewed made visible. | Reviewers score distinct corpora, confirm intent preservation, and test a change spanning repeated document conventions. |
| TASK-22 | Add tone and strategic feedback | TASK-19 TASK-10 | Language | manual | L07 L08 L09 | Calibrate tone labels, add delivery alternatives and launch impact suggestions only for evaluated settings. | A scored fixture set verifies the tone indicator, off switch, preserved intent and cases where the assistant abstains. |
| TASK-23 | Qualify multilingual proofreading | TASK-19 TASK-20 | Language | manual | L13 L14 | Build per-language packs and detection; evaluate correctness and finished-sentence clarity independently for each advertised language. | The language coverage table includes evaluators, examples, results and unsupported operations. |
| TASK-24 | Measure performance and accessibility | TASK-10 TASK-11 TASK-19 | Windows QA | manual | W10 W11 W14 | Measure key-to-glyph overhead with checking on/off and run the card workload under load. Exercise NVDA and JAWS, high contrast and reduced motion. | Dated traces and screen-reader observations meet the release thresholds or identify a failing scope that must be fixed. |
| TASK-25 | Ship the scoped local-writing beta | TASK-11 TASK-14 TASK-15 TASK-16 TASK-17 TASK-18 TASK-20 TASK-24 | Release | both | W01 W02 | Build the development-signed QA package, test clean install, update and rollback, and document the passing local-writing host combinations. | QA artifact, verified clean-account logs and a dated support table are available. Trusted signing and public release are tracked in TASK-44. |

## 4. Add generative writing

Design: [model service and UI](04-writing-and-ai.md). Use synthetic or authorized passages for service and host tests.

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-26 | Connect the inference service | TASK-10 TASK-19 | Services | manual | A11 | Implement authorization, queueing, cancellation, usage policy and response validation. Retain local checking on failure. | Integration report covers timeouts, limits, revoked context and retries with no unintended edits. |
| TASK-27 | Rewrite a selected paragraph | TASK-26 TASK-08 | AI + Windows | manual | A01 A02 | Add the paragraph affordance, presets, custom prompts, previews, retry, copy and revision-checked acceptance. | Tests show single Undo, preservation of names/numbers and rejection of a response for an edited paragraph. |
| TASK-28 | Qualify multilingual rewrites and translation | TASK-27 TASK-23 | Language | manual | A03 A04 | Evaluate rewrite languages and translation locales separately; implement source override, glossary preservation and long-input handling. | A language-pair report and rich-text selection test document fidelity and boundary behavior. |
| TASK-29 | Deliver desktop drafting and brainstorming | TASK-26 TASK-08 | AI + Windows | manual | A05 A06 A07 | Add blank-field drafting and contextual prompts in a supported Windows editor. Outlook contextual replies remain outside the current release scope. | Generate and retry a draft, preview and insert once into the intended blank field, and undo it. Brainstorm from an explicit text selection, then cancel without editing. Reject stale results after switching drafts. |
| TASK-30 | Deliver desktop chat and explicit context | TASK-26 TASK-10 | AI + Windows | manual | A08 A09 | Verify account-specific reference routes, show the active attachment, permit removal, and protect context across window switches. | Windows recording and restricted-account trace distinguish observed reference controls, proposed controls and actual shared content. |
| TASK-31 | Deliver personal voice | TASK-27 TASK-20 | Language + services | manual | A10 | Enroll authorized examples, edit profile traits, compare a message and a document, then delete the profile. | A blind fidelity evaluation, entitlement test and deletion test pass for the advertised route. |

## 5. Build Word document tools and close provenance gaps

Design: [document checks and Authorship](05-documents-teams-and-agents.md). Record real Word evidence for each document-level claim.

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-32 | Retrieve source matches and format citations | TASK-11 | Search + Word | manual | D01 D02 | Integrate an authorized source corpus, align matched passages and format APA, MLA and Chicago references from metadata. | Word tests include a seeded quotation, unmatched passage, incomplete metadata, copy action and interrupted scan. |
| TASK-33 | Evaluate and surface the AI-text estimate | TASK-11 | Language + Word | manual | D03 | Qualify a detector across genres and languages and expose uncertainty, abstention and actual scan scope. | The release evaluation reports false positives; the Word UI and tier restrictions match the support record. |
| TASK-34 | Implement per-document Authorship tracking | TASK-11 | Word integration | manual | D04 D05 | Add opt-in, pause, stop and deletion. Record observable event origins and preserve unknown intervals. | A two-document test proves isolation and correctly labels pre-existing text, ordinary corrections and known generative edits. |
| TASK-35 | Prove or bound external paste attribution | TASK-34 | Word integration | manual | D06 | Investigate a permissioned source signal with controlled human, browser and AI-origin pastes. Test denial and unknown sources. | Feasibility report shows reproducible attribution and its limits, or records why fallback to unknown is necessary. A limited result keeps D06 open. |
| TASK-36 | Build shareable reports, replay and Canvas handoff | TASK-34 | Word + services | manual | D07 D08 | Generate a scoped report, optional replay and revocable sharing, then submit the link through a configured assignment. | A second account sees only authorized content. A revoked URL fails; optional replay and gaps are accurately represented. |

## 6. Deliver organization workflows and enterprise controls

Design: [team and enterprise features](05-documents-teams-and-agents.md).

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-37 | Implement personal and shared snippets | TASK-08 TASK-20 | Windows + services | manual | T01 T02 T03 | Build the picker, insertion shortcut, personal and group collections, required fields and localization. | A writer creates and expands a snippet with one Undo. A second group cannot see it; empty, escaped and date fields behave as specified. |
| TASK-38 | Specify and implement bulk snippet import | TASK-37 | Services | manual | T04 | Define template format, duplicates, partial errors and rollback before implementing the import UI and endpoint. | Import the mixed-validity fixture twice. Report the same accepted and rejected records without duplicate snippets; verify the Windows picker. |
| TASK-39 | Publish style rules and brand tones | TASK-20 TASK-22 | Language + services | manual | T05 T06 | Version group rules and brand profiles, handle conflicting preferences and invalidate client caches on rollout or rollback. | Two tenants receive only their rules. A rollback changes the next check and brand-tone feedback passes calibration. |
| TASK-40 | Implement Knowledge Share and account reporting | TASK-11 TASK-20 | Services + Word | manual | T07 T08 T09 | Add permission-filtered definitions and term administration, then deliver opt-in aggregate reporting. | Open a term card in Word’s read-only Viewing mode. Verify catalog permissions, revocation and retry-safe opt-in account metrics separately. |
| TASK-41 | Enforce managed enrollment and group policy | TASK-10 TASK-20 | Enterprise | manual | E01 E02 E03 E07 W02 | Deliver managed sign-in, central installation, group app exclusions and capability flags with local and service enforcement. | Test silent management, signed-out/personal/work accounts, two groups and offline expiry on a managed machine. |
| TASK-42 | Enforce domain policy and DLP | TASK-18 TASK-26 | Windows + browser | manual | E04 E05 | Enforce locally configured domain/subdomain restrictions before capture and redact configured sensitive values before remote checking. | In native-only and companion modes inspect synthetic outgoing requests, revoke policy mid-check and verify range mapping near redactions. Record browsers without a reliable native origin signal. |
| TASK-43 | Prove and enforce Word sensitivity labels | TASK-11 TASK-41 | Enterprise + Word | manual | E06 | Obtain a supported current-document label signal, handle absent/unknown labels and cancel work immediately on restricted labels. | A managed Word test with two labels, a mid-request change and no outgoing protected content passes. Without a reliable signal, block this task. |

## 7. Release the Windows writing assistant

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-44 | Certify the core Windows release | TASK-21 TASK-22 TASK-23 TASK-25 TASK-28 TASK-29 TASK-30 TASK-31 TASK-32 TASK-33 TASK-35 TASK-36 TASK-38 TASK-39 TASK-40 TASK-42 | Release + host QA | both | - | Verify the scoped core Windows QA candidate and document its performance, quality, deployment, rollback and supported fields. Retain outstanding release checks in the audit. | Record the development-signed QA candidate, clean-account recovery and evidence for the tested scope. Public distribution still requires trusted signing and signed-candidate verification. |

## 8. Add the optional Go companion and certify full scope

The core release has no dependency on these tasks. Teams pursuing the companion can start its ready work as soon as its listed prerequisites pass. Source: [connected desktop workflows](05-documents-teams-and-agents.md).

| ID | Task | After | Owner | Check | Features | Work and deliverable | Done when and evidence |
|---|---|---|---|---|---|---|---|
| TASK-45 | Build the Go-style workspace, attachments and tasks | TASK-26 TASK-30 | Windows + services | manual | G01 G02 G03 | Add the opt-in workspace, file parsing and durable jobs with cancel, resume, notifications and approval states. | Restart during a job, upload a corrupt and oversized file, remove an attachment and confirm a task resumes exactly once. |
| TASK-46 | Ship the writing agents | TASK-45 TASK-27 TASK-31 | Language | manual | G04 G05 G06 G07 | Deliver Humanizer, Paraphraser, Reader Reactions and résumé assistance from the workspace with independent evaluations. | Produce four agent-specific records covering fidelity, accept/dismiss/Undo, simulated audience feedback and preservation of supplied résumé facts. |
| TASK-47 | Connect sources, actions and custom agents | TASK-45 | Services | manual | G08 G09 G10 | Implement permission-filtered evidence, connector revocation, previewed actions and versioned custom agents with declared scopes. Exercise the supported internal library and review queue for this release. | A revoked source disappears, an unapproved action changes nothing, and a retried approval executes only once. Document supported destinations and external-provider gaps. |
| TASK-48 | Implement reliable event and schedule routines | TASK-47 | Services | manual | G11 | Define idempotency keys, timezone, persisted schedules and revocation for one timer and one connector event. | An event replay, clock change, worker restart and pause/revoke test produce the documented number of runs. |
| TASK-49 | Prove proactive cues and mail labeling | TASK-45 TASK-47 | AI + mail | manual | G12 | Observe the entitled Windows reference, identify the owner of a cue or label, and test dismissal in each advertised in-scope integration. | Report eligibility and exact host support. Link a repeatable demonstration or record an unavailable surface with its limitation. |
| TASK-50 | Audit all features before claiming parity | TASK-44 TASK-46 TASK-48 TASK-49 | Release | manual | - | Reconcile all 76 feature items and the 676 assigned checks across 20 surfaces. Record the comparison status and evidence gaps for the current scope. | Publish the validated evidence index and remaining gaps. Record unverified reference coverage explicitly. Claim parity only for capabilities with matched evidence. |

## Evidence handoff

For a host task, attach one report containing feature and host IDs, Windows and app versions, account tier/policy, integration mode, fixture, expected and observed results, date, and links to recordings or traces. For a model task, include corpus/version, language or category metrics, and reviewer outcome. For a release, include artifact digest, build ID and rollback result. Store synthetic samples or consented captures and keep ownership of evidence with the product team.

Use execution IDs such as **TASK-37** in runner commands. Use the linked inventory’s feature IDs, such as **T01** for personal snippets, in host-test evidence.
