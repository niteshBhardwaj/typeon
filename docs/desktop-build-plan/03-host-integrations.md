# 3. Integrate with Windows editors

[Build plan](README.md) · Previous: [Rust engine](02-shared-rust-engine.md) · Next: [Writing features and AI](04-writing-and-ai.md)

**Deliverable.** A list of supported editor versions with independently verified reading, positioning, replacement, and Undo. Use this list both for routing at runtime and for the public compatibility page.

## 1. Define the adapter contract

Expose `identifyTarget`, `readSnapshot`, `getVisibleRects`, `replaceIfCurrent` and `observeChanges`. Return explicit results for unavailable, denied, stale, timeout, rejected, and applied. Track these capabilities separately: editable text, selection, reliable word geometry, interactive annotations, checked replacement, native Undo, and document-wide access. A field with working geometry and no reliable edit can still display a mark and a **Copy** action.

For each feature request, pick a single adapter for the target. Prefer the editor’s official document API when active, then a verified native adapter, then a selection-only review card. Support a paste-in review window for a writer who chooses to provide their own text. A protected or blocked target always stops automatic capture.

## 2. Certify hosts in this order

Enter the exact OS, editor build, field type, adapter used and pass/fail separately for each tested combination.

| Target | First surface to test | Observable result |
|---|---|---|
| Windows Notepad 11.2609.11.0 on Windows build 26300.9711 x64 | Plain-text **Text editor** control (`RichEditD2DPT`) | Passed reading, scrolling, zoom, checked replacement and native Ctrl+Z in the installed app. TypeOn verified the UI Automation selection and sent one undoable native replacement. [TASK-09 evidence](../../evidence/TASK-09-notepad.txt) |
| Standard Win32 Edit fixture | Single-line text and multiline geometry | Passed native replacement and Undo in the single-line control. [TASK-08 evidence](../../evidence/TASK-08-review.txt) |
| Windows RichEdit 50W 10.0.22621.1 on Windows build 22631.6199 x64 | Formatted WinForms RichTextBox in a separate process | Verified inline geometry, hover, single-run replacement and selected-text Improve. Both preserved bold, italic and color. A single native Undo restored the original RTF. Mixed styles offered Copy. Protected and stale ranges rejected edits. |
| T3 Code (Beta) 0.1.16.0 on Windows build 22631.6199 x64 | Writable multiline Chromium composer | Verified underlines, popup replacement, selected-text Improve and whole-draft Improve in an unsent 4,901-unit draft. Exact replacement and one-step Undo passed. Copy and replace uses the Windows clipboard. |
| Scrivener and iA Writer for Windows | A long document in the main editor; a different open document or preview | Run separate tests for list scope, navigation, dismissing an issue and Undo. Inspect each current Windows build. |
| Word desktop | Document body, tables and tracked changes | Inspect true annotations, review list near the cursor, rich-text replacement, coauthor edits and a read-only document. Run with and without eligible Microsoft 365 access. |
| Outlook classic | Inline reply, separate compose window and subject | The badge stays attached to the draft; accepting a change preserves signature, links, recipients and send behavior. |
| New Outlook | Reply, forward and detached compose | Live certification is pending. Desktop checking skips this host until it has a verified compose integration. [TASK-13 evidence](../../evidence/TASK-13-new-outlook.md) |
| PowerPoint 16.0.20625.20108 on Windows build 26300.9711 x64 | Editable slide text box and speaker notes | The manual check, selected-word replacement, and native Undo passed in both fields. TypeOn offered no inline review at the tested zoom levels. [TASK-14 evidence](../../evidence/TASK-14-powerpoint.txt) |
| Excel 16.0.20625.20108 on Windows build 26300.9711 x64 | In-cell editing and formula bar | In-cell prose passed with Check sample and manual replacement. Formula-bar prose showed an underline and a copy-only review card. Both edits changed only the target cell and supported native Undo. Formulas, computed values and selected neighbors were preserved. [TASK-15 evidence](../../evidence/TASK-15-excel.txt) |
| OneNote 16.0.20625.20108 on Windows build 26300.9711 x64 | Separate note outlines, bulleted list, and page switch | Inline suggestions follow the caret paragraph. Copy suggestion plus native paste and Undo preserved bold text, italics, bullets, and neighboring text. The review card and overlay cleared on page change. [TASK-16 evidence](../../evidence/TASK-16-onenote.txt) |
| Teams, Slack, Discord, WhatsApp | Test each composer and each reply thread separately | Preserve mentions, emoji, draft and send behavior; a read-only message produces no correction. Include the WhatsApp file caption. |
| Chrome 158.0.8127.38, Edge 158.0.4370.33 and Firefox 160.0.1 on Windows | Local HTML input, protected controls, two draft tabs and a long-form editable page | The desktop marked an ordinary input and cleared it on tab changes. The companion checked enabled origins and provided exact ranges in the long-form fixture. Protected reads and duplicate marks were absent. Hosted webmail, Word Online and Google Docs remain unverified. [TASK-18 evidence](../../evidence/TASK-18-browsers.txt) |
| Go desktop panel and external handoffs | Chat/tasks, tenant admin console and Canvas submission | Record these as companion surfaces. A report link opening in Canvas is a separate observation from authorship tracking in Word. |

Grammarly documents individual suggestion cards in Outlook, PowerPoint, Excel and OneNote, and a list view in Word and several long-form editors. Its Windows release notes also describe distinct new Outlook, Discord and WhatsApp cases. The [feature-by-host matrix](08-windows-test-matrix.md) assigns every feature to its checks. [Office on Windows](https://support.grammarly.com/hc/en-us/articles/115000271392-How-to-add-Grammarly-to-Microsoft-Office-on-Windows) · [Review-list hosts](https://support.grammarly.com/hc/en-us/articles/13109786615309-How-can-I-view-a-list-of-Grammarly-s-suggestions) · [Windows release notes](https://support.grammarly.com/hc/en-us/articles/19810879382285-Grammarly-and-Superhuman-Go-bug-resolution-updates-and-release-notes)

## 3. Build the Word companion

1. Create an Office.js Word add-in for the desktop Word builds you support. Register a task pane and document-change events. Detect the required Word API set and subscription at runtime or handle the service’s unavailable response. Microsoft’s annotation feature requires a connected Microsoft 365 subscription.
2. On a paragraph change, capture paragraph text with its revision. Analyze through a Rust-to-WebAssembly build of the pure checker for local work, or the same versioned checker on your authorized service. The Office add-in runs in a web runtime and cannot directly load the desktop DLL. Version the rule packs in each distribution together.
3. Use `paragraph.insertAnnotations(...)` to attach critiques and popup actions. Translate engine offsets into validated paragraph-relative spans. Keep a map of your annotation IDs, revisions and expected text. Dispose of old annotations and regenerate them when content changes or the file reopens.
4. On a popup action or list click, reread the target. Apply one replacement with `Word.Range.insertText(replacement, Word.InsertLocation.replace)` when the action is owned by your code. If Word already applied the selected suggestion, handle the event as confirmation and skip a second insertion. Verify result, formatting and Undo in each supported Word build.
5. Handle paragraph deletion, document reordering and coauthor changes. Pages, headers, tables, text boxes, footnotes, tracked revisions and read-only documents each need explicit coverage. Display the portion actually reviewed. Show list-only feedback when reliable annotations are unavailable.
6. Start with an explicit **Use Word add-in for Word** setting. When enabled, the Windows client suppresses its overlay for Word. To automate later, positively identify the same document/session and expire ownership on close or timeout. On an uncertain handoff, show a manual recovery action and prevent duplicate annotations.

[Microsoft Word annotation walkthrough](https://learn.microsoft.com/en-us/office/dev/add-ins/word/annotations) · [Word range operations](https://learn.microsoft.com/en-us/javascript/api/word/word.range?view=office-js)

## 4. Add browser coverage when website-level control is needed

1. Start with one browser, one domain and an ordinary editable field. Request only the origin permissions needed for enabled sites. Disable capture on password fields, excluded sites and unavailable contexts before reading any page content.
2. In contenteditable regions, map a text snapshot to DOM ranges. Use visible character rectangles for marks and the particular editor’s supported edit path for changes. Inputs and textareas have different geometry; ship a review card until their alignment is verified. Canvas-based editors require their own supported integration.

Google Docs now has a document-bound review sidebar for selected text, with Go to text and Copy. It uses Google’s document selection API and the packaged checker in the sidebar. Live host qualification and in-place editing remain open. [Google Docs setup](../../apps/google-docs/README.md)
3. Assign ownership explicitly. A desktop exclusion for an entire browser plus a site-aware extension is a workable first configuration. Later, a native messaging bridge can coordinate ownership per tab/frame; validate sender and session identity. Coordinate the user’s block list before starting capture.
4. Test reloads, nested frames, zoom, RTL, multiple tabs and two monitors. Extension-only behavior, such as a double-click dictionary, can have its own roadmap without becoming a dependency of the Windows desktop client.

## 5. Ship a useful fallback and a diagnostic record

Store an operational result such as `Windows / Word build / body / read yes / geometry yes / native annotations yes / replace yes / Undo passed / date`. Use synthetic or consented test documents and keep text out of normal diagnostics. Include the app version and last known failure when a previously tested host changes. Re-test on host updates and permit a targeted feature rollback.

If a host reveals only a selection, offer **Review selection**. If editing is unavailable, offer **Copy suggestion**. If content is inaccessible, offer a deliberate paste-in window. If a document-wide scan covers only an excerpt, label the excerpt. The user should always know where an action will apply and what has actually been reviewed.
