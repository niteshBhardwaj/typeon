# Write with TypeOn

**Feature proposal · Windows desktop · 18 December 2026**

**Status** Implemented for the initial Windows desktop hosts. See the [implementation and verification record](winui-migration.md#december-18---write-with-typeon-desktop-implementation) for tested behavior and open release checks. The original plan below describes intended behavior and targets. [Try the local interaction example](write-with-typeon-demo.html) for prewritten samples and simulated fields. That example cannot read other windows, query AI or change a real document.

**Recommended first release.** Support the private TypeOn desk, verified Windows text fields, the T3 Code composer and Notepad, gated separately. Ship prompt creation, useful starter choices, editing, insertion and Undo together. Keep the remaining apps on explicit Copy until their integrations pass the same tests.

[Interaction](#1-interaction-contract) · [AI behavior](#2-context-and-useful-ai-behavior) · [Host coverage](#3-where-typeon-can-offer-this-safely) · [Privacy and recovery](#4-policy-controls-and-failures) · [Delivery and tests](#5-delivery-order)

See the [first live ChatGPT evaluation](write-quality-261218.md) for the synthetic brief scores, failure cases and results of the five follow-up requests.

## The experience to aim for

A writer focuses an empty T3 Code composer. A quiet dot appears beside the first character position. On hover it becomes a pencil. Clicking opens **Ask TypeOn to help me write…** with three useful starting points. The writer chooses **Describe your design idea**, types “a calm reading app for commuters”, chooses **Visual design**, and selects **Draft**.

> Design a reading screen for commuters. Use a single column, adjustable type and a subtle progress indicator. Show how the screen looks in daylight and at night. Include the empty library and a way to resume the last book.

The writer can edit that prompt, ask for a shorter version, or return to the previous one. **Insert into T3 Code** places the approved text in the same empty composer. It stays unsent. One host Undo returns to the empty composer. If the writer simply starts typing, the dot disappears and ordinary spelling, grammar and clarity checking takes over.

**Product rule.** Help with the next writing decision. An AI can suggest a structure, ask for a missing fact, draft and revise. Only the writer decides what enters another app. A prompt written for another AI is plain text. TypeOn never executes it.

## What already exists

The December 18 baseline is commit `736bc22`. Extend these paths so the shortcut, launcher and pencil cannot disagree.

| Source | Implication for implementation |
|---|---|
| [MainWindow.Rewrite.cs](../../../../../../../apps/windows/WritingAssistant/MainWindow.Rewrite.cs) | The shortcut and launcher already call `OpenDraftAsync` for an empty snapshot. `CanRewrite` permits a ChatGPT connection, but the draft path requires a TypeOn service account and a captured snippet insertion. A ChatGPT-only user can hit a silent return. |
| [DraftWindow.cs](../../../../../../../apps/windows/WritingAssistant/DraftWindow.cs) | The existing centered WinUI tool already generates, cancels, watches for changes and inserts. It picks the first single-paragraph alternative and clears the preview on stale focus. Extract its session logic and extend the UI. |
| [FocusMonitor.cs](../../../../../../../apps/windows/WritingAssistant.Focus/FocusMonitor.cs) and [WindowsFocusSource.cs](../../../../../../../apps/windows/WritingAssistant.Focus/WindowsFocusSource.cs) | The observer distinguishes a captured passage from a bounds-only field. A zero-length paragraph alone cannot establish that the entire field is empty. T3 has a separate whole-composer path. |
| [SnippetInsertion.cs](../../../../../../../apps/windows/WritingAssistant.Focus/SnippetInsertion.cs), [NativeEditHost.cs](../../../../../../../apps/windows/WritingAssistant.Focus/NativeEditHost.cs) and [ComposerEdit.cs](../../../../../../../apps/windows/WritingAssistant.Focus/ComposerEdit.cs) | Reuse revocation, exact readback, native edit and guarded paste patterns. The snippet route is scoped to plain EDIT. A verified nonempty range replacement in T3 does not prove a zero-length insertion works. |
| [InferenceProtocol.cs](../../../../../../../shared/preferences/InferenceProtocol.cs), [InferenceClient.cs](../../../../../../../apps/windows/WritingAssistant.Engine/InferenceClient.cs) and [ChatGptConnection.cs](../../../../../../../apps/windows/WritingAssistant.Engine/ChatGptConnection.cs) | The service already defines `draft` with an empty passage. ChatGPT preview currently rejects that operation. Add explicit support, prompt mapping and validation before advertising it. |
| [FloatingSurface.cs](../../../../../../../apps/windows/WritingAssistant/FloatingSurface.cs), [FloatingPlacement.cs](../../../../../../../apps/windows/WritingAssistant.Badge/FloatingPlacement.cs) and [InlineCardPalette.cs](../../../../../../../apps/windows/WritingAssistant/InlineCardPalette.cs) | Reuse the existing floating host, display conversions, theme tokens and accessible controls. Keep the writing desk, global hooks, tray, selection tools and Rust correction pipeline intact. |

## 1. Interaction contract

| Event | Expected behavior |
|---|---|
| Focus settles | Only the active, visible, eligible editor gets a dot. Wait about 250 ms to avoid flashing while tabbing. Recheck identity before showing. No AI request, account refresh or text change. |
| Hover, pen or touch | A 7–8 DIP accent dot expands into a 28–32 DIP pencil in about 120 ms. Allow a single click or tap directly on the dot. Keep a stable pointer target as it expands. Hover never takes keyboard focus. |
| Click or invoke **Draft or rewrite** | Capture the destination while it still has focus. Open a compact card next to it, focus the multiline instruction box and show three contextual starter buttons below. The launcher opens the same session. Preserve the configurable shortcut, currently Ctrl+Shift+F9. |
| Choose a starter | Fill an editable instruction or ask for one short detail. Never discard a prompt already in progress. Offer a visible way back to the other starters. No automatic submission. |
| Draft | Show which provider will receive the instruction and any optional context. Disable duplicate dispatch. Show **Stop** immediately. Present incremental text only where supported and keep Insert disabled until a validated final answer arrives. |
| Preview | Offer an editable draft, **Shorter**, **Another version**, **Previous**, **Edit prompt**, **Copy** and a primary action naming the destination. Respect length and line limits. Do not silently flatten paragraphs. |
| Insert | Revalidate the original editor, apply exactly one edit and verify the result. Return the caret to the end, close the card and resume normal checking. Do not send Enter, press Send, save a file or submit a form. |
| Change or dismiss | User typing, paste, IME composition or selection hides the idle dot immediately. Escape stops a request first, then dismisses. Outside clicks never pull focus back. Suppress the dot after dismissal or Undo until a new focus session or explicit invocation. |

**Placement.** Measure the actual empty caret or first editable line in screen coordinates. Favor the leading gutter, mirror for RTL and keep the caret, placeholder, selection, spellcheck marks and host buttons unobstructed. A local hit target must never steal a text click. If space is tight, use a safe field corner or the launcher. If position is uncertain, skip the dot. Reanchor on scroll, resize, monitor/DPI changes and window movement. Hide immediately when clipped or obscured. Only one inline surface may own the anchor at a time.

**Visual and accessible behavior.** Target a 360–420 DIP wide card with 12–16 DIP insets, a single accent action, readable labels and an internal scroll region for long previews or 200% text. Flip above or below within the monitor work area. Use the shared WinUI resources, CommunityToolkit.Mvvm commands and Composition opacity/scale transitions around 120–180 ms. No pulsing dot. Honor reduced motion, high contrast, light/dark themes and touch targets up to 44 DIP where space permits. Keep the idle marker out of the host's Tab order. Provide a named UI Automation action, launcher access and the existing keyboard route. Tab and Shift+Tab move through the card. Enter adds a line in the prompt, Ctrl+Enter requests a draft, and Insert requires its own activation. Respect IME composition. Announce completion, failure and confirmed insertion once, never each token.

## 2. Context and useful AI behavior

Start with a local classification of the focused control and supported host. The user can override it with **Writing for**. A T3 composer implies a prompt, not necessarily a design task. Do not infer the user's project from the screen. Adjust suggestions from the user's own brief once supplied.

| Surface | Immediate starters | Useful optional detail |
|---|---|---|
| T3 Code / AI prompt | Describe your design idea · List features to include · Turn notes into a prompt | Visual design, behavior or acceptance tests |
| Blank document | Outline a proposal · Write an opening paragraph · Create a meeting agenda | Audience and purpose |
| New email body | Draft a follow-up · Ask for feedback · Write a polite request | Warm or direct, desired next step |
| Team message | Share an update · Ask for help · Explain a blocker | Short message or structured update |
| Supported title or subject | Suggest a title · Write a subject line · Make it specific | Character limit |
| Unknown but verified writing surface | Help me start · Turn notes into a draft · Brainstorm ideas | User chooses the format |

### Suggested automation

1. **Offer useful ideas immediately.** Render curated, localized starters on open. Add **Suggest with AI** for fresh prompts. An optional setting can refresh them on deliberate open after provider disclosure. Never spend a request on focus or hover. Only send an approved broad category, language and an explicitly shared brief. Keep the original set if the user starts interacting or the response arrives late.
2. **Ask once when it matters.** If the brief is ambiguous, offer one optional question with two or three answers and **Skip**. “What should the prompt emphasize?” is useful for a prototype. Skip questions when the user already supplied enough detail. For missing names, figures or dates, ask or mark an editable placeholder. Never invent them.
3. **Produce the requested artifact.** In prompt mode, write a reusable prompt with goal, constraints and a way to judge success. In email mode, produce only the requested message. In document mode, honor outline versus prose. Match the selected language, tone and length. Keep commentary outside the insertable text.
4. **Refine without losing work.** Keep up to three versions in memory for this session, including manual edits before a revision. Show simple follow-ups appropriate to the draft. Let the writer undo a revision separately from the host's Undo. Never change the preview after the writer starts editing it.
5. **Optional later additions.** Pin a starter per category, reuse an explicitly saved writing style, or offer a visible checklist of missing requirements for a complex prompt. Support selected reference material only through a separate, removable, previewed attachment with its own permission. No background memory of prompts, unrelated windows, clipboard or document contents.

**Bounded AI contract.** Use the existing generation channel for drafting, with an empty passage, a nonempty instruction of at most 1,024 UTF-16 units, and one to three alternatives up to 4,096 units each. Count any added instruction text before submission. Show remaining space and never truncate. Add a specific ChatGPT draft branch and validate responses on both routes. Do not route generation through chat to bypass limits or policy. Keep initial revisions within the contract. A longer prior draft needs a separately specified revision request, explicit permission and length checks before remote refinement.

**For AI suggestions**, introduce a versioned, capability-checked operation with the same generation controls. Accept at most three unique localized labels and editable prompt seeds. Bound each label to 48 characters and seed to 240, validate response IDs and lengths, and reject markup, commands, links as actions, unexpected fields and duplicate or empty options. Treat model output as untrusted text. The client owns buttons and destinations. Render curated fallbacks on malformed, slow or unavailable responses. Never reorder choices under the pointer or keyboard focus.

## 3. Where TypeOn can offer this safely

**An empty writing destination is a positive finding.** Require a supported foreground editor, a visible writable control, a collapsed caret at its logical start, and proof that the whole editable target is empty. Allow a known host's structural end marker only after testing it. Preserve real spaces, tabs, line breaks, zero-width characters, inline objects, quoted replies and signatures. A placeholder is acceptable only when the underlying value is demonstrably empty. A blank paragraph inside a nonempty document, a failed read, a truncated excerpt or a bounding rectangle alone never qualifies. A future **Continue here** action for nonempty documents would need a separate insertion contract.

| Destination | Planned capability and release condition |
|---|---|
| TypeOn's own blank, private writing desk | Bind directly to the owned editor and its revision. One native selection edit with Undo. Do not enable remote drafting in shared or restricted drafts. Never recurse into TypeOn's own prompt. |
| Verified Windows plain text field | First external insertion route. Reuse native capture and one undoable edit with exact readback. Respect single-line and length constraints. Exclude generic short form controls unless they are certified writing targets. |
| T3 Code composer | Priority integration. Verify a genuinely empty full composer and collapsed selection through UI Automation. Prove a single paste, unsent text, focus recovery and one Undo in a disposable conversation. Do not assume a zero-width range behaves like an existing correction. |
| Notepad and supported multiline editors | Verify the document, active tab, caret and newline convention. Prove preservation of formatting and one Undo. Test blank lines inside populated documents as negative cases. |
| Classic Outlook and supported web writing areas | Enable per host only after verifying editor identity, body boundaries, empty state, tab/domain and undo behavior. Never write into address or recipient controls, signatures or quoted replies. Respect existing delegation so only one surface owns the editor. |
| Word and new Outlook | Keep the current desktop exclusions. Word belongs to the document-bound add-in. New Outlook needs a dedicated compose check. A later host-owned action must prove its own empty target, permission, write and Undo support. Do not force a desktop dot onto either app. |
| Google Docs, embedded/canvas editors, unsupported rich text | If a reliable target cannot be established, offer independent drafting and explicit Copy through the launcher where policy permits. Do not inject by guessed coordinates or require an extension for the desktop release. |
| Passwords, one-time codes, payment inputs, address bars, terminals, formulas, search, protected, excluded, paused, locked or unknown fields | No automatic dot, no field-based AI or insert. Apply existing privacy checks before inspecting content. Unknown permission or target identity fails closed. |

### The insertion guarantee

1. A proposed `DraftTarget` records field identity, process/window, document or tab identity when available, revision, caret, type/limits, policy and account generation, and the permitted insertion method. Capture on a worker while the editor still owns focus. Never hold an implicit “last active app” destination.
2. A single `DraftSession` owns the prompt, versions, observation, cancellation and one-use insertion permission. Allow the deliberate editor-to-card focus handoff. A different field, document, user edit, closed host or lost watch invalidates the destination, even if the field is empty again. Stop pending requests and ignore late replies. Do not use a timer to reclaim focus.
3. On explicit Insert, verify the card still owns the interaction. Restore only the original target, then recheck identity, policy, document, full emptiness, caret, writability, formatting and fit immediately before dispatch. Serialize double clicks and revoke on cancellation. If the destination has changed, show **The field changed. Your draft is still here.** Offer Copy or explicit re-selection only if still allowed. A changed account, lock, exclusion or policy revocation clears protected material immediately.
4. Prefer one undoable native edit. For verified T3 paste, label the action **Paste into T3 Code** and disclose clipboard replacement before use. Require a user decision, use non-roaming, history-disabled content, and recheck clipboard ownership, modifiers and focus. Never overwrite a newer clipboard value or synthesize keystrokes for the draft. Offer Copy when automation cannot be trusted. A provider that cannot reliably protect focus stays copy-only.
5. Compare readback to the approved preview with only documented host newline normalization. Only confirmed edits get success feedback. If dispatch may have occurred and readback fails, show **Check the field before trying again**. Do not retry, paste a second time or undo an unknown host edit. Test Ctrl+Z in the host, including empty, multiline, emoji and right-to-left drafts.

## 4. Policy, controls and failures

- **Preferences → Writing assistance.** Offer **Show the writing dot**, **Shortcut only**, per-app or per-site suppression, **AI starter suggestions** and a visible provider choice. Respect managed AI and rewrite restrictions, checking pause, exclusions, site permissions and account changes. Start in a limited opt-in pilot. Keep ordinary local corrections independent.
- **Transparency.** State which service receives what before the first request. Default to the typed instruction plus visible choices and locale. No automatic screenshots, page contents, filenames, window titles, URLs, message history, clipboard reads or neighboring documents. If content policy flags sensitive input, block and let the user edit. Never silently switch accounts or providers.
- **No provider or offline.** Show local starter templates and an editable manual draft. Allow manual insertion into certified targets subject to policy. Label AI as unavailable and offer Connections when permitted. Never pretend templates are AI, queue prompts for later, or retry on reconnect.
- **Failure recovery.** Preserve approved local input on timeout, quota exhaustion or service errors, show an actionable message and allow explicit retry. A partial stream, malformed response or stale version cannot be inserted. On ordinary target loss retain a detached draft in memory only while the card remains open and permitted. Clear on close, account switch, lock or quit. No automatic history.
- **Diagnostics.** Record counts, elapsed times, route class, result and failure codes in opt-in QA traces. Never record prompts, outputs, surrounding text, clipboard data, window titles, URLs or identifiers that reveal a document. Test with sentinel strings and inspect outbound requests and logs.

## 5. Delivery order

Each phase is independently testable. Treat the desktop release and each additional host as separate decisions.

**Session states.** Hidden → Eligible → Pencil → Prompt → Generating → Preview → Applying → Confirmed. Direct tap and shortcut may skip Pencil. Stop returns to Prompt with the instruction intact. A lost target moves to Detached and disables insertion. A policy change closes the session. An uncertain dispatch ends in Unconfirmed and consumes the insertion permission. The production implementation must model those outcomes explicitly so retries cannot repeat a write.

| Order | Work and proposed owner in code | Exit test |
|---|---|---|
| P0 · 1 | Characterize the current shortcut and launcher. Add `DraftEligibility` and `DraftTarget` in WritingAssistant.Focus. Separate eligibility, anchor availability, generation and insertion permissions. Add synthetic editors and delayed providers. | Empty, occupied, unknown, protected and changed states are distinct. Exercise the ChatGPT-only silent path and T3 empty range before building on them. |
| P0 · 2 | Extract `DraftSession` and a WinUI view model from DraftWindow. Route shortcut, launcher and the new marker through one coordinator. Build a nonactivating dot, anchored card, settings and fallback using the existing floating surface. | Complete a local vertical test from focus through a simulated draft, edit, insert and one Undo in a native fixture and the private desk. No extra per-keystroke reads or AI calls. |
| P0 · 3 | Implement both approved draft providers, local starters, privacy disclosure, provider selection, optional single question, preview, cancellation, retry and version handling. Verify service and ChatGPT paths independently. | Both account types, disconnected state, disabled policy, rate limits, revoked credentials, timeout, invalid output and out-of-order responses have visible, safe results. |
| P0 · 4 | Implement and certify an empty T3 composer route, then Notepad multiline insertion. Keep each route behind its own switch. | For each enabled host prove one insertion and one Undo, no submission, target-change protection and clipboard race handling. Unsupported routes stay labeled Copy. |
| P1 · 5 | Add the AI starter contract, user-controlled context category, prompt-specific follow-ups and optional AI revisions. Add a public set of synthetic quality prompts and expected behaviors. | No requests for focus or hover. User-approved suggestions arrive without moving controls. Invalid AI responses fall back. Review quality by context and language. |
| P1 · 6 | Expand tested hosts individually, run the release matrix and pilot with the opt-in setting. Ship a per-feature and per-host rollback switch. | Publish a support table with separate statuses for detection, generation, insertion, focus return and Undo. Re-run all existing review and accessibility checks before default enablement. |
| Later | User-pinned starters, opt-in personal style, previewed reference attachments and a separate Continue here design. | Each needs its own privacy, quality and host tests. No autonomous sending, app control or browsing. |

### Release tests and proposed targets

- **State and races.** Extend [FocusMonitorTests](../../../../../../../apps/windows/WritingAssistant.Tests/FocusMonitorTests.cs), [SnippetTests](../../../../../../../apps/windows/WritingAssistant.Tests/SnippetTests.cs) and [InferenceTests](../../../../../../../apps/windows/WritingAssistant.Tests/InferenceTests.cs). Cover whitespace, structural empty markers, ambiguous reads, IME, fast tabbing, multiple windows with identical titles, edits then deletion, revoked policy, clipboard contention, double-click and late responses. Require zero unintended edits, submissions or unapproved requests.
- **End to end.** Extend the synthetic editor and [inline review checks](../../../../../../../apps/windows/qa/Test-InlineReview.ps1). Add a blank-composer scenario to [T3 checks](../../../../../../../apps/windows/qa/Test-T3Composer.ps1) using only synthetic unsent text. Test manual dismissal, direct typing, scrolling, paste, cancellation, alternate previews, exact readback, focus recovery and one Undo. Repeat across supported app versions. Require 100 successful controlled insertion/Undo cycles per enabled route and zero writes in the negative cases. Keep live results separate from fixtures.
- **Access and rendering.** Keyboard-only, touch, Narrator/NVDA, JAWS where available, high contrast, reduced motion, 100–200% text scaling, RTL, light/dark, monitor edges, docked windows and mixed DPI. Confirm the dot never displaces text, traps focus or hides a caret. Verify audible announcements with the real screen reader.
- **Performance.** Compare [idle measurements](../../../../../../../apps/windows/qa/Measure-Idle.ps1) with feature off/on. Target p95 under 350 ms from stable eligible focus to dot including debounce, under 100 ms for the first card frame on a warm path, and under 50 ms from input notification to hiding the dot. No new idle text reads, no idle AI traffic, and no work on the UI thread that waits on a provider. Run 30 minutes idle plus 1,000 focus/open/close cycles. Compare handles, retained memory and typing latency to baseline and investigate growth before rollout.
- **Writing quality.** Review at least 60 synthetic briefs across the six contexts, including vague requests, explicit constraints, mixed languages and malicious quoted text. Score relevance, format, faithfulness, language and editability. Target at least 90% usable first drafts with minor edits, no invented critical facts and no actions taken from generated text. Include a real provider run with authorized test accounts before claiming production quality.
- **Rollback.** Disabling the dot removes its UI and observers, cancels outstanding work and leaves the existing shortcut, launcher, underlines, selection tools and Rust checking available according to policy. Disable an unsafe insertion route independently of drafting.

**First milestone to demonstrate.** In a disposable editor, focus an empty field, hover the dot, choose a starter, edit a sample draft, insert once and undo once. Repeat with a different field focused during generation and prove it stays untouched. This is the minimum useful slice before opening the feature to more apps.
