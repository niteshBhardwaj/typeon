# Windows feature-by-feature checklist

[Plan overview](README.md) · [Feature-by-host test matrix](08-windows-test-matrix.md)

**Scope.** Grammarly for Windows in other applications, plus separately labeled Go, account, and education workflows a Windows user may reach. Reference review dated November 26, 2026. 76 checklist items: 40 covered by a design, 31 partially specified, and 5 missing a proven implementation route or specification. The counts include optional companion workflows and engineering checks, so they are not a vendor feature count.

**Design status.** **Covered** means the implementation plan identifies a route and an acceptance test. **Partial** identifies an unresolved host, data, model-quality or policy decision. **Missing** identifies a feature whose implementation mechanism or specification still has to be established. A checklist entry alone does not close a gap.

**Delivery status.** The checklist retains the planning baseline. The [TASK-50 evidence index](../../evidence/TASK-50-feature-findings.md) records TypeOn checks and open coverage by feature. Check a box only after its required host results are evidenced, capability probes are resolved to a documented support boundary, and restricted cases pass.

## Open gaps to resolve first

- [D06 External paste-source and AI-source attribution](#d06) — Prove a permissioned source signal in a real Word document. Deny clipboard access and paste from an unknown source; show unknown rather than guessing.
- [T04 Bulk snippet import](#t04) — Specify import template, duplicate handling and partial-failure recovery. Import mixed valid/invalid records; verify the resulting picker contents.
- [E06 Confidential mode for labeled Word files](#e06) — Prove a supported source of the active Word sensitivity label. Changing the label mid-request must clear results and stop protected content from being sent.
- [G11 Scheduled and event-driven routines](#g11) — Specify durable scheduling, timezone and duplicate-event handling. Test one scheduled and one connector-triggered routine; revoke access during a run.
- [G12 Proactive cues and email labeling](#g12) — Confirm the eligible Windows account and actual surface, define integration and dismissal, and test one cue or label. No Outlook support claim until observed.

## Coverage by area

| Area | Covered | Partial | Missing |
|---|---:|---:|---:|
| [Windows setup and review UI](#area-w) | 12 | 2 | 0 |
| [Language and writing suggestions](#area-l) | 10 | 5 | 0 |
| [Rewriting, translation and chat](#area-a) | 5 | 6 | 0 |
| [Word document checks and Authorship](#area-d) | 4 | 3 | 1 |
| [Personal and team writing tools](#area-t) | 4 | 4 | 1 |
| [Enterprise policy enforced on Windows](#area-e) | 3 | 3 | 1 |
| [Optional Go workspace on Windows](#area-g) | 2 | 8 | 2 |

<a id="area-w"></a>
## Windows setup and review UI

Implementation: [Widget and UI](01-widget-and-inline-corrections.md). Official reference: [Desktop user guide](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Windows Office apps](https://support.grammarly.com/hc/en-us/articles/115000271392-How-to-add-Grammarly-to-Microsoft-Office-on-Windows) · [List view](https://support.grammarly.com/hc/en-us/articles/13109786615309-How-can-I-view-a-list-of-Grammarly-s-suggestions) · [Shortcuts](https://support.grammarly.com/hc/en-us/articles/24059143083277-Can-I-use-my-keyboard-to-navigate-Grammarly-for-Windows-and-Mac) · [Screen readers](https://support.grammarly.com/hc/en-us/articles/26521773751821-Can-I-use-screen-readers-with-Grammarly-for-Windows-and-Mac) · [Blocking apps and sites](https://support.grammarly.com/hc/en-us/articles/4406998780813-How-to-choose-where-Grammarly-for-Windows-and-Mac-works) · [Windows deployment](https://support.grammarly.com/hc/en-us/articles/4422076438029-How-to-deploy-Grammarly-for-Windows).

- [ ] <a id="w01"></a>**W01 · Install, sign in, update and quit** — **Covered**. Install on a clean account, use the tray, update in place, sign out and uninstall. Check whether startup preferences survive.
- [ ] <a id="w02"></a>**W02 · Managed silent deployment** — **Partial**. Specify detection and upgrade rules. Install and remove through Intune and Configuration Manager, testing per-user and machine deployment separately.
- [ ] <a id="w03"></a>**W03 · Floating badge and issue count** — **Covered**. Type two issues without losing focus. Switch fields and verify the count and badge follow the active draft.
- [ ] <a id="w04"></a>**W04 · Drag widget, remember anchor, collapse** — **Covered**. Move the badge away from Send, reopen it, and verify the remembered position and bounds on another display.
- [ ] <a id="w05"></a>**W05 · Inline underlines and clickable targets** — **Partial**. Resolve hit testing per custom control. Scroll, wrap, zoom, click and select normally; only the correct word opens its card.
- [ ] <a id="w06"></a>**W06 · Review, explain, accept, dismiss and Undo** — **Covered**. Open from either word or badge. Inspect the explanation, accept one edit and dismiss another. Ctrl+Z restores the correct formatted span.
- [ ] <a id="w07"></a>**W07 · Review-all list and cursor-relative scope** — **Covered**. Move through a 20-page Word document. Compare against Grammarly’s documented next-ten-page window. In browsers test Word Online and individual long-form sites.
- [ ] <a id="w08"></a>**W08 · Individual draggable Office suggestion cards** — **Covered**. Create two issues, move through cards and switch windows. Test each Office editor independently.
- [ ] <a id="w09"></a>**W09 · Screen-edge tab and review panel** — **Covered**. Reveal, open, move vertically and collapse the tab. Record account type and whether the current rollout shows a tab or badge.
- [ ] <a id="w10"></a>**W10 · Keyboard commands and focus restoration** — **Covered**. Open via Ctrl+Alt+Shift+G, toggle sidebar via Ctrl+Shift+G, navigate with Tab and activate with Enter or Space. Escape returns to the draft.
- [ ] <a id="w11"></a>**W11 · Screen reader review** — **Covered**. Test NVDA and JAWS separately. Announce issue, alternatives and result, then restore the caret without repeated badge announcements.
- [ ] <a id="w12"></a>**W12 · Pause, block an app/site and unblock** — **Covered**. Right-click the widget or tab. Test one-hour expiry, persistent block, exclusion removal, and absence of reads while blocked.
- [ ] <a id="w13"></a>**W13 · Sensitive-field suppression** — **Covered**. Focus a synthetic protected field while an earlier check is pending. No text is captured or sent and the previous mark disappears.
- [ ] <a id="w14"></a>**W14 · Motion, contrast and multiple displays** — **Covered**. Product quality check. Test reduced motion, high contrast, mixed DPI and display changes; measure animation pacing and typing latency.

<a id="area-l"></a>
## Language and writing suggestions

Implementation: [Writing engine and settings](04-writing-and-ai.md). Official reference: [Writing controls](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Personal dictionary](https://support.grammarly.com/hc/en-us/articles/115000091491-How-do-I-use-my-personal-dictionary) · [Multilingual suggestions](https://support.grammarly.com/hc/en-us/articles/39345737251469-Introducing-Multilingual-Suggestions) · [Strategic suggestions](https://support.grammarly.com/hc/en-us/articles/25351804320397-Introducing-strategic-suggestions) · [Tone feedback](https://support.grammarly.com/hc/en-us/articles/10674801783309-How-do-Grammarly-s-tone-suggestions-work) · [Consistency checks](https://www.grammarly.com/blog/writing-tips/consistency-issues-in-writing/).

- [ ] <a id="l01"></a>**L01 · Spelling and ranked replacements** — **Covered**. Repeat a misspelling twice. Accept a ranked replacement at one occurrence and leave the other intact.
- [ ] <a id="l02"></a>**L02 · Grammar and agreement** — **Covered**. Correct “We was ready” while preserving “I was ready” elsewhere in the same paragraph. Undo once.
- [ ] <a id="l03"></a>**L03 · Punctuation, casing and spacing** — **Covered**. Check real errors alongside URLs, decimal numbers and already-correct punctuation.
- [ ] <a id="l04"></a>**L04 · Clarity, concision and full-sentence edits** — **Covered**. Compare a shorter sentence, keep its deadline and names, and preserve adjacent formatting after acceptance.
- [ ] <a id="l05"></a>**L05 · Engagement and vocabulary enhancements** — **Covered**. Review a contextual alternative and dismiss a single occurrence.
- [ ] <a id="l06"></a>**L06 · Fluency and inclusive language** — **Partial**. Obtain and evaluate separate representative corpora; test appropriate suggestions and false positives independently.
- [ ] <a id="l07"></a>**L07 · Tone detection and toggle** — **Covered**. Try short, medium and long drafts, inspect the tone details, then turn detection off. Compare with the documented 150–2,000-character indicator window.
- [ ] <a id="l08"></a>**L08 · Delivery and tone rewrites** — **Covered**. Preview a diplomatic rewrite. It must preserve the recipient, request and deadline.
- [ ] <a id="l09"></a>**L09 · Strategic or impact suggestions** — **Partial**. Evaluate a buried request with eligible American-English settings and check that disabling the feedback takes effect.
- [ ] <a id="l10"></a>**L10 · Personal dictionary** — **Covered**. Add a name, delete it, restart, then verify that Windows respects the synced change.
- [ ] <a id="l11"></a>**L11 · Five English dialects** — **Covered**. Switch between US, UK, Canadian, Australian and Indian English. Test a reviewed example in each.
- [ ] <a id="l12"></a>**L12 · Personal suggestion-category preferences** — **Covered**. Disable a category on an eligible account and verify other suggestions remain in two hosts.
- [ ] <a id="l13"></a>**L13 · Automatic language detection and multilingual correctness** — **Partial**. Evaluate spelling, grammar and punctuation separately for the 24 additional reference languages. Language packs require reviewer sign-off.
- [ ] <a id="l14"></a>**L14 · Multilingual clarity, fluency and concision** — **Partial**. Check finished sentences, including Japanese. Record Chinese correctness separately from clarity, which the published list omits.
- [ ] <a id="l15"></a>**L15 · Consistency across a document** — **Partial**. Probe the Windows reference with mixed date styles, quotes and hyphenation. Specify document-wide aggregation and safe handling of a partially reviewed draft.

<a id="area-a"></a>
## Rewriting, translation and chat

Implementation: [Rewriting and chat](04-writing-and-ai.md). Official reference: [Paragraph rewrites](https://support.grammarly.com/hc/en-us/articles/30916398193037-Introducing-paragraph-level-rewrites) · [Translation](https://support.grammarly.com/hc/en-us/articles/27518589299725-Introducing-Grammarly-s-translation-feature) · [Generative assistance](https://support.grammarly.com/hc/en-us/articles/14528857014285-Introducing-generative-AI-assistance) · [Windows AI Chat](https://support.grammarly.com/hc/en-us/articles/32955241736973-AI-Chat-in-Grammarly-for-Windows-and-Mac-user-guide) · [Personal voice](https://support.grammarly.com/hc/en-us/articles/23153676821773-View-and-customize-your-voice-profile).

- [ ] <a id="a01"></a>**A01 · Selected passage and paragraph rewrite controls** — **Covered**. Use hover and selection entry points. Compare improve, rephrase, shorter, formal and friendly alternatives.
- [ ] <a id="a02"></a>**A02 · Custom revision, retry, insert, accept or copy** — **Covered**. Retry a custom instruction, cancel, copy and accept. Edit the original while waiting and verify stale text cannot overwrite new work.
- [ ] <a id="a03"></a>**A03 · Multilingual paragraph rewrites** — **Partial**. Evaluate English plus the six additional reference languages. Verify protected numbers, names and intent.
- [ ] <a id="a04"></a>**A04 · Translation and regional choices** — **Partial**. Evaluate the 19 published language/locale choices, detection and overrides. Test around the reference 4,000-character boundary and your chosen chunking behavior.
- [ ] <a id="a05"></a>**A05 · Compose and insert a draft** — **Covered**. Open the compose entry, generate and retry, then insert into the intended blank field.
- [ ] <a id="a06"></a>**A06 · Brainstorm, outline and contextual prompts** — **Covered**. Use a quick prompt on highlighted text. Inspect ideas in the panel and cancel without altering the draft.
- [ ] <a id="a07"></a>**A07 · Suggested email replies** — **Partial**. Identify available thread context in each host. A reply must use the right conversation, preserve recipients and remain unsent.
- [ ] <a id="a08"></a>**A08 · Desktop AI chat, summaries and feedback** — **Covered**. Open the edge tab on an eligible individual account. Summarize, explain and ask for feedback. Repeat on a restricted account.
- [ ] <a id="a09"></a>**A09 · Active-window context and attachment choice** — **Partial**. Check exactly what the Windows build shares. Switch windows, remove an attachment and block a target. Confirm availability of an alternate-window picker on Windows before claiming parity.
- [ ] <a id="a10"></a>**A10 · Personal voice profiles and voice rewrites** — **Partial**. Enroll writing samples, edit traits, compare document versus message voice, and delete the profile. Verify the plan-specific route and evaluate fidelity.
- [ ] <a id="a11"></a>**A11 · Usage allowances and service interruption** — **Partial**. Define the product policy, then simulate account-specific counters, resets and rate limits for chat and widget generation separately. Local typing stays responsive.

<a id="area-d"></a>
## Word document checks and Authorship

Implementation: [Document checks](05-documents-teams-and-agents.md). Official reference: [Windows host restrictions](https://support.grammarly.com/hc/en-us/articles/115000090632-I-can-t-activate-the-plagiarism-checker) · [Citations on source matches](https://support.grammarly.com/hc/en-us/articles/115000091452-Plagiarism-Checker-user-guide) · [AI detection](https://support.grammarly.com/hc/en-us/articles/28936304999949-AI-Detector-user-guide) · [Authorship](https://support.grammarly.com/hc/en-us/articles/29548735595405-Introducing-Authorship) · [Canvas handoff](https://support.grammarly.com/hc/en-us/articles/49943102128653-Submit-your-Authorship-report-for-a-Canvas-assignment).

- [ ] <a id="d01"></a>**D01 · Plagiarism scan and matched sources** — **Partial**. Obtain licensed retrieval data, seed a quotation, and verify links and no-match cases. Test Word and use Go’s agent as a separate entry point.
- [ ] <a id="d02"></a>**D02 · Copy citations for a source match** — **Covered**. Choose APA, MLA and Chicago for a known match and copy the result. Handle absent author or date without inventing metadata.
- [ ] <a id="d03"></a>**D03 · AI-generated-text estimate** — **Partial**. Evaluate a detector, scope, false positives and uncertainty. Test individual and organization entry points. A score does not establish authorship.
- [ ] <a id="d04"></a>**D04 · Start, pause and stop Authorship in Word** — **Covered**. Opt in for one document only. Verify that earlier text and a paused interval retain unknown origin.
- [ ] <a id="d05"></a>**D05 · Distinguish typed, proofreading and generative edits** — **Partial**. Use a known sequence and verify the attribution of observable edits. Ordinary change notifications cannot identify every external action.
- [ ] <a id="d06"></a>**D06 · External paste-source and AI-source attribution** — **Missing**. Prove a permissioned source signal in a real Word document. Deny clipboard access and paste from an unknown source; show unknown rather than guessing.
- [ ] <a id="d07"></a>**D07 · Authorship breakdown, replay and sharing** — **Covered**. Inspect origins, turn replay off, preview a report, revoke its link and check the recipient’s view. Compare coverage above and below the reference 20-page reliable tracking range.
- [ ] <a id="d08"></a>**D08 · Submit report for a Canvas assignment** — **Covered**. Configure an assignment, select sharing/replay options, submit its link and verify what the instructor can open.

<a id="area-t"></a>
## Personal and team writing tools

Implementation: [Personal and organization tools](05-documents-teams-and-agents.md). Official reference: [Snippets and creation shortcut](https://support.grammarly.com/hc/en-us/articles/4403077145485-Create-snippets) · [Style rules](https://support.grammarly.com/hc/en-us/articles/360043832652-Create-style-rules) · [Brand tones](https://support.grammarly.com/hc/en-us/articles/4403544890253-Set-brand-tones) · [Knowledge Share reading surfaces](https://support.grammarly.com/hc/en-us/articles/16664924710797-Add-terms-to-Knowledge-Share) · [Account reporting](https://support.grammarly.com/hc/en-us/articles/21940617172877-Track-your-writing-progress).

- [ ] <a id="t01"></a>**T01 · Personal snippets and shortcuts** — **Covered**. Open the backslash picker, create and insert a response with Enter, then undo. Test the Windows Alt+Shift+S creation shortcut.
- [ ] <a id="t02"></a>**T02 · Shared snippet collections and groups** — **Covered**. Assign a collection, compare two users, revoke group membership and sync.
- [ ] <a id="t03"></a>**T03 · Advanced snippet form fields** — **Partial**. Define empty-field and escaping rules. Preview placeholders, choices, date/name and cancellation before insertion.
- [ ] <a id="t04"></a>**T04 · Bulk snippet import** — **Missing**. Specify import template, duplicate handling and partial-failure recovery. Import mixed valid/invalid records; verify the resulting picker contents.
- [ ] <a id="t05"></a>**T05 · Team style rules and explanations** — **Covered**. Publish a preferred term and explanation to one group, verify its card, then update and roll it back.
- [ ] <a id="t06"></a>**T06 · Brand-tone alignment** — **Partial**. Calibrate the classifier; test desired and discouraged tones for two different teams.
- [ ] <a id="t07"></a>**T07 · Knowledge Share term cards** — **Covered**. Open a term in Word Editing and read-only Viewing mode. Native Read Mode and Outlook are deferred for the current release. Chrome companion coverage is site specific.
- [ ] <a id="t08"></a>**T08 · Knowledge Share aliases, lists and admin edits** — **Partial**. Import terms/aliases and a preset list, update the definition and remove it. Verify access rights and expiry of cached results.
- [ ] <a id="t09"></a>**T09 · Progress and team analytics handoff** — **Partial**. Check that the account surface records a Windows event exactly once. Define reporting metrics and who may view them.

<a id="area-e"></a>
## Enterprise policy enforced on Windows

Implementation: [Desktop enterprise policy](05-documents-teams-and-agents.md). Official reference: [Managed Mode](https://support.grammarly.com/hc/en-us/articles/8341171286541-Configure-Managed-Mode) · [Client controls](https://support.grammarly.com/hc/en-us/articles/27455112673165-Manage-client-apps-controls) · [App controls](https://support.grammarly.com/hc/en-us/articles/27454187430029-Manage-application-controls) · [Domain controls](https://support.grammarly.com/hc/en-us/articles/27448664194957-Manage-domain-controls) · [DLP](https://support.grammarly.com/hc/en-us/articles/27458670736525-Enable-Data-Loss-Prevention-DLP) · [Confidential mode](https://support.grammarly.com/hc/en-us/articles/27455819234317-Enable-confidential-mode).

- [ ] <a id="e01"></a>**E01 · Managed Mode and organization sign-in** — **Covered**. Enroll the device and test signed-out, personal and authorized work accounts. Checking starts only in an allowed session.
- [ ] <a id="e02"></a>**E02 · Available, managed or blocked client** — **Covered**. Apply each installation state to one group and compare self-installed and centrally installed clients.
- [ ] <a id="e03"></a>**E03 · Group or organization app exclusions** — **Covered**. Block an executable for one group. Verify enforcement over a conflicting personal preference and compare an unaffected user.
- [ ] <a id="e04"></a>**E04 · Domain restrictions and subdomains** — **Partial**. Verify both extension-off and extension-on paths, an exact domain and its subdomain. A trustworthy native-only origin signal remains open.
- [ ] <a id="e05"></a>**E05 · DLP before remote checking** — **Partial**. Test synthetic sensitive patterns, inspect the redacted outgoing request and apply a neighboring edit. Validate leakage controls and offset mapping.
- [ ] <a id="e06"></a>**E06 · Confidential mode for labeled Word files** — **Missing**. Prove a supported source of the active Word sensitivity label. Changing the label mid-request must clear results and stop protected content from being sent.
- [ ] <a id="e07"></a>**E07 · Feature and agent access by policy** — **Partial**. Test separate switches for AI, paragraph rewrites, Authorship and one agent. Confirm server-side enforcement and define offline expiry.

<a id="area-g"></a>
## Optional Go workspace on Windows

Implementation: [Optional connected desktop workspace](05-documents-teams-and-agents.md). Official reference: [Windows Go workspace](https://support.grammarly.com/hc/en-us/articles/47423900529933-Superhuman-Go-app-guide) · [Agents and connectors](https://support.grammarly.com/hc/en-us/articles/40642362241293-About-Superhuman-Go-agents-and-connectors) · [Custom agents and routines](https://support.grammarly.com/hc/en-us/articles/47453002811021-Create-and-configure-agents-with-the-agent-builder) · [Humanizer](https://support.grammarly.com/hc/en-us/articles/38552339652109-Humanizer-user-guide) · [Paraphraser](https://support.grammarly.com/hc/en-us/articles/38552469933837-Paraphraser-agent-user-guide) · [Reader Reactions](https://support.grammarly.com/hc/en-us/articles/38552519578893-Reader-Reactions-user-guide) · [Résumé Builder](https://support.grammarly.com/hc/en-us/articles/45441636399117-Resume-Builder-user-guide) · [Knowledge Checker](https://support.grammarly.com/hc/en-us/articles/47729899197197-Knowledge-Checker-user-guide).

- [ ] <a id="g01"></a>**G01 · Enable Go and select an agent** — **Covered**. Open Go from the Windows client and Start menu, choose an agent and return to the same writing session.
- [ ] <a id="g02"></a>**G02 · Upload, drag or paste attachments** — **Partial**. Choose supported parsers. Test file picker, drag-and-drop, pasted image, corrupt files, size/count limits and removal of attachments.
- [ ] <a id="g03"></a>**G03 · Recent tasks, background work and approvals** — **Partial**. Choose durable job storage. Close the window mid-job, reopen it, see its approval/completion and resume once.
- [ ] <a id="g04"></a>**G04 · Humanizer and saved voices** — **Partial**. Create a voice from a sample, compare two versions and remove it. Evaluate meaning and voice preservation.
- [ ] <a id="g05"></a>**G05 · Paraphraser styles and per-change review** — **Covered**. Choose a style, accept one paragraph, dismiss another and undo only the accepted edit.
- [ ] <a id="g06"></a>**G06 · Reader Reactions** — **Partial**. Select an audience and inspect simulated questions and optional revisions. Validate that feedback is grounded in the draft.
- [ ] <a id="g07"></a>**G07 · Résumé Builder** — **Partial**. Supply known work history and verify facts section by section. Record which editing/export steps open a separate web surface.
- [ ] <a id="g08"></a>**G08 · Knowledge Checker and cited evidence** — **Partial**. Retrieve evidence from an authorized source, inspect a conflicting claim and revoke access. Verify beta availability on the actual Windows build.
- [ ] <a id="g09"></a>**G09 · Connector retrieval and confirmed external actions** — **Partial**. Select providers, verify scopes, connect/revoke, cancel one action and prove an approved retry cannot duplicate an external write.
- [ ] <a id="g10"></a>**G10 · Agent Store and custom agents** — **Partial**. Install/remove an agent, create one with scoped tools, then publish and revoke it. Record desktop vs linked web configuration.
- [ ] <a id="g11"></a>**G11 · Scheduled and event-driven routines** — **Missing**. Specify durable scheduling, timezone and duplicate-event handling. Test one scheduled and one connector-triggered routine; revoke access during a run.
- [ ] <a id="g12"></a>**G12 · Proactive cues and email labeling** — **Missing**. Confirm the eligible Windows account and actual surface, define integration and dismissal, and test one cue or label. No Outlook support claim until observed.

## Product boundaries

- Windows Word is the desktop target for plagiarism scanning and Authorship. Google Docs Authorship uses a browser extension. Test a browser companion in a separately labeled run. [Windows availability](https://support.grammarly.com/hc/en-us/articles/115000090632-I-can-t-activate-the-plagiarism-checker) · [Authorship surfaces](https://support.grammarly.com/hc/en-us/articles/29548735595405-Introducing-Authorship).
- Knowledge Share has a distinct read workflow in Word and in incoming Outlook messages. A read-only Word glossary card can be correct even when ordinary proofreading is disabled. [Knowledge Share host and field restrictions](https://support.grammarly.com/hc/en-us/articles/16664924710797-Add-terms-to-Knowledge-Share).
- Desktop AI-chat controls can vary by account and rollout. The Windows tab and widget are both documented; verify controls on the Windows edition, especially alternate-window attachment. Test optional Go with its feature switch on and off. [Desktop AI Chat](https://support.grammarly.com/hc/en-us/articles/32955241736973-AI-Chat-in-Grammarly-for-Windows-and-Mac-user-guide) · [Go settings](https://support.grammarly.com/hc/en-us/articles/40642362241293-About-Superhuman-Go-agents-and-connectors).
- Browser double-click synonyms, source-page auto-citations, the Editor/iPad Goals dialog, and workflows specific to Grammarly Docs belong to other products. The Go catalog may show an agent such as AI Grader; record which surface actually performs the operation before assigning it to Windows. [Synonyms](https://support.grammarly.com/hc/en-us/articles/115000091531-View-synonyms-or-vocabulary-enhancements) · [Citation surfaces](https://support.grammarly.com/hc/en-us/articles/9182359307917-How-to-generate-citations-and-a-bibliography) · [Goals](https://support.grammarly.com/hc/en-us/articles/360054679292-What-are-Goals) · [Docs](https://support.grammarly.com/hc/en-us/articles/38552281546765-Docs-Grammarly-s-new-AI-writing-surface) · [Go catalog](https://support.grammarly.com/hc/en-us/articles/47423900529933-Superhuman-Go-app-guide).
- Grammarly announced retirement of Tab-to-correct Quick Fix and legacy App Actions. Ordinary keyboard review and authorized Go connector actions have their own rows. [Quick Fix retirement](https://support.grammarly.com/hc/en-us/articles/40896955451277-Quick-fix-feature-is-being-discontinued) · [App Actions status](https://support.grammarly.com/hc/en-us/articles/41945157808269-App-actions-feature-has-been-discontinued).
- SSO, group membership and tenant identity supply desktop policy inputs. Standalone SCIM provisioning, audit-log APIs, organization-wide ROI analytics and key-management consoles would require a separate service plan. [Plan comparison](https://www.grammarly.com/plans).

## Keeping the checklist current

Compare new vendor release notes against these items. Record the Windows build, account tier and host for any observed change. Add a row and a host assignment for newly verified desktop behaviors, and keep optional catalog items identified by name and version. [Windows release notes](https://support.grammarly.com/hc/en-us/articles/19810879382285-Grammarly-and-Superhuman-Go-bug-resolution-updates-and-release-notes).
