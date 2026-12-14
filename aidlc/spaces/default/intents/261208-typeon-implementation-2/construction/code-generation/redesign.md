# TypeOn redesign roadmap

The Windows launcher hosts WinUI inside a WinForms review surface. The DLL and browser, Word and Docs Wasm clients share Rust. External focus capture is separate from the draft editor. Findings below come from source, tests and the existing English evaluation.

| Order | Finding | Implementation and verification |
| --- | --- | --- |
| 1 | Launcher, chat, selection, inline review and tool windows mix fixed colors and shared styles. | Align surfaces, typography, interaction states and system motion preferences. Build the Windows client. |
| 2 | English spelling regenerates candidates per occurrence and style overlap scans scale poorly. Some real words and omitted apostrophes escape detection. | Bound reuse to one request, index ranges, add conservative contextual rules and negative controls. Compare native and Wasm results. |
| 3 | Draft review requires manual checks, loses dismissals on correction and builds a new string per bulk edit. The paragraph worker can stop on transport errors. | Validate snapshots, bound live checks, test atomic edits and dismissal tracking. |
| 4 | New users see chat instead of practice. The example differs from its preview. Filters omit style. Account options compete with writing. | Lead with an offline sample, put review actions, dictionary and insights next to the draft, and group settings. Keep draft versions, sharing, snippets, voice, guided writing, workspace, agents, connectors and mail. |
| 5 | Browser popup and in-page review assume light mode. Add-ins differ in hierarchy. | Coordinate focus, layout and motion across companion surfaces. Build assets and run host tests. |

Keep automatic draft checks local. Require explicit action for online rewrites. Avoid silent autocorrect, duplicate dashboards and a second persistent store for draft text. Keep the existing privacy, sync and storage contracts.

The synthetic English baseline detected 28/30 spelling, 23/31 grammar and 23/28 punctuation errors with one false positive. Treat subsequent scores as regression measurements because these gaps are known.

## Implementation and verification

- The launcher now routes directly to WinUI pages, with a compact view and a wider side-by-side workspace. Setup offers an offline sample. Writing preferences are grouped into six sections. The launcher, editor, tool pages, chat and companion panes share a teal palette. Transitions respect system motion preferences.
- Live checks wait 360 ms after typing or 800 ms above 4,096 UTF-16 units. They use the existing local checker without a remote guide request. Manual checks remain available. The draft library's existing 32,768-unit limit is the cutoff for automatic checks. Stale results must match text, revision and preference version. A failed guide transport no longer terminates the paragraph worker.
- DraftReview validates a complete batch, builds one replacement, and shifts the positions of untouched dismissals. The editor applies the result as one undoable change. Manual edits and preference changes clear temporary decisions. Only the live-check preference is newly persisted. Browser alternatives and dismissal history stay in the current review.
- Removing the redundant hidden navigation pane simplified routing. Unpackaged Windows builds also export two compiled dictionaries from the existing WinUI index. This fixed a reproducible theme resource lookup failure in the test session. The SDK index is still shipped.
- Release solution build passed with zero errors and zero warnings. Windows tests passed 290/290, Rust 27/27, and JavaScript 98/98. Browser, Word and Docs bundles built. The published Windows app opened in an isolated profile and switched through all launcher destinations. Native automation exercised setup, dismissal, restore, bulk acceptance, undo, redo, live checking and navigation. The test session reported the tray icon unavailable.
- English fixture detections were 30/30 spelling, 31/31 grammar and 26/28 punctuation, with zero unmatched detections. Top-ranked replacements matched 86/89 labels. One contraction receives a combined apostrophe and capitalization fix where the label requests capitalization alone. The style fixture matched 18/21 changes. Multilingual, delivery and brand-tone checks passed.
- Warm Wasm median times in ms before and after were 26.13 to 1.89 for repeated typos, 4.21 to 3.87 for mixed edits, 2.38 to 2.45 for clean long text, and 0.06 to 0.07 for a short paragraph. These are local measurements and exclude rendering.
- Remaining release checks include live hosted Word, Docs and browser sessions, connected account flows, assistive technology, multiple display scales and a fresh independent writing corpus. Rust formatting passed. Clippy was unavailable in this toolchain.

## Follow-up verification on 12 December 2026

Spelling now avoids weak substitutions for productive verb forms and favors plausible past-tense corrections. The independent sentence comparison, sampling method, and first and subsequent results are recorded under engine/evaluation/jfleg. On the separate 172-row development sample, 45 changes reduced distance to a reference, 14 increased it and five had equal distance. The two language modes agreed. The original 89-error set still had 87 exact-span detections with 86 correct first choices and zero extra detections.

A connection attempt now has its own status and validates address, account ID and key locally. Multiple requests during an exchange trigger one fresh sync. Seven direct validation cases passed against the compiled library. We checked the three field names in the XAML separately. The earlier local service and group runs passed 18 checks, including six with desktop profile and client code.

Rust passed 28 tests, Node passed 110, multilingual checks passed 358 and delivery passed 27. Brand tone passed 66 assessments. The latest packaged Word and Docs review panes passed 240 and 300 px layout checks at 100%, 150% and 200% text with simulated hosts. Browser corrections, native undo and exclusion passed on the local page.

The follow-up Windows build log reached zero errors and three warnings, including two test assertion warnings addressed in source and a XAML checksum mismatch during editing. Automatic approval review rejected Windows automation, the build/test command and both local QA server sessions after Visual Studio telemetry requests with unverified contents. The browser reported its results before those sessions stopped. The final label and test edits still need a clean Windows run. Live external accounts, native assistive technology and installed add-ins remain unverified.

## Draft alternatives and contextual checks on 12 December 2026

Windows draft review uses the chosen wording for individual and bulk edits. It shifts unaffected decisions after accepted edits and validates the complete batch before writing. Browser review remembers each choice during navigation, dismissal and restoration. Its help lists available shortcuts and its status describes the current option.

The checker now handles more agreement, auxiliary verbs, spelling, punctuation and clarity cases. The original synthetic set matched 88 of 89 spans with 87 correct first choices. Automatic language mode matched 43 of 48 spans on the second synthetic set, up from 32. The strict style result was 20 of 21. A grammar rule supplied the remaining expected sentence. Both human-reference samples were reused for regression checks. See engine/evaluation/jfleg for the results, including changes that increased distance.

All 31 Rust and 112 JavaScript tests passed. The Chromium, Firefox, Word and Google Docs packages rebuilt offline. Isolated draft engine checks passed for multiple choices, dismiss and restore, batch acceptance, offset adjustment, clearing choices and emoji boundaries. The Windows build, integrated tests and local QA server remain on hold at the user's request. Installed add-ins, real account sign-in and spoken screen-reader output still require live verification.

## Companion review and short replies on 12 December 2026

Word keeps the chosen alternative when another card is dismissed. It rejects invalid choices before claiming an edit. Google Docs previews all usable alternatives and remembers their wording when dismissals are undone. Copy, manual paste, and paired Accept use the chosen wording. Without the companion, Prepare edit describes the manual handoff.

The English engine now preserves first-person contractions, handles short replies in automatic mode, and skips variable labels and mandative subjunctives. Prose spacing checks recognize selected sentence boundaries inside dotted tokens and accidental double periods. Deliberate emphatic punctuation and ellipses remain intact.

Offline results were 34 Rust tests, 115 JavaScript tests, 358 multilingual checks, 27 delivery checks and 66 brand tone assessments, all passing. The packaged engines in Word, Docs, Chromium and Firefox matched the evaluation hash and passed the same short editing example. The original set matched 88/89 exact spans. The second set matched 46/48 with no flagged control passages. One mismatch corrects “of” to “have” within “could of” and the other preserves “!!”. The separate 172-sentence regression sample changed 65 sentences. Of these, 46 moved closer, 14 moved farther away and five remained equally distant. The earlier live verification limits still apply.

## Offline recovery and writing checks on 12 December 2026

Tray registration retries independently from global shortcut registration. Reopening TypeOn raises the current workspace for that profile. The launcher repositions on display and work-area changes. Isolated checks with a simulated shell passed startup failure, exponential retries, repeat broadcasts, recovery, hotkey dispatch, icon selection and disposal. The placement calculation passed 84 cases across seven scales. A separate isolated signal check passed launch during startup, reopening, profile separation and shutdown. These checks exclude the live Windows shell and visual layout.

The checker protects technical terms and handles additional past participles, inverted questions, contractions and modal errors. New regression cases include clean relative clauses. The earlier human-reference results describe a previous engine hash. Only the summary counts and line selections were available offline, so no fresh human-reference score is claimed.

Rust passed 36 tests and Node passed 118. Multilingual, delivery and brand tone passed 358, 27 and 66 cases. English exact-span scores stayed at 88/89 and 46/48. Chromium, Firefox, Word and Docs packaged checkers matched the release Wasm hash and produced the same five example outputs. The Docs pairing popup now uses shared styling, offers a manual copy fallback and clears expired codes. The Windows build, native UI checks and local QA server remain paused. Real account sign-in, installed hosts and assistive technology still require live verification.

## Release checks and accessible review on 12 December 2026

The signing, deployment and detection scripts now share a required-file check for the desktop runtime, managed DLLs, app resources, WinUI themes, accessibility files and notices. The deployment driver uses throwaway directories and test certificates. PowerShell 7.7 reported 24 checks passed before automatic approval review stopped the deployment command because of a Visual Studio telemetry request with unverifiable contents. There is no confirmed second-shell result. Keep that run on hold with the Windows build, desktop UI automation and QA server. No production installation or signing was performed.

The read-only launch check found the native Windows checker older than the Rust sources. The launcher checks each component independently. The Windows review changes revalidate selected wording after a guide check, give removals a visible alternative label, and announce a numbered preview when navigating. Both sample corrections matched the packaged checker in automatic and US English modes. The XAML parsed and the 85 declared event bindings inspected resolved to handlers in the partial class. These are source checks. The new UI automation assertions and Windows tests still require an approved run.

The browser can accept a removal only for a nonempty verified range in a supported editor. Unsupported removals have manual instructions. JavaScript passed 121 tests. The Chromium, Firefox, Word and Google Docs package verification passed.

## Everyday English and delayed review actions on 12 December 2026

The shared English fixture covers 29 corrections and 19 clean passages. It checks the final wording and UTF-16 ranges for verb forms, contractions, possessives and phrasal verbs. It includes names, abbreviations, technical text and plural nouns that should stay unchanged. Turning off punctuation now suppresses spelling suggestions for common missing apostrophes while ordinary spelling suggestions remain available.

A delayed Word reply can no longer clear a newer review or unlock a pending group edit with the same key. Two tests reproduced these failures before the change. Docs pairing now blocks repeated submissions and concurrent selection actions. A failed connection leaves the previous review available.

All 38 Rust and 124 JavaScript tests passed offline. Chromium, Firefox, Word and Docs matched the release checker and passed 53 examples in each of two language modes. The Docs pairing extension passed its package checks. The simulated hosts do not verify live editor behavior.

Synthetic English exact spans stayed at 88/89 and 46/48. The second set includes a narrower edit for “could of” that produces the expected wording. Direct speech and repeated exclamation marks remain open punctuation cases. Style matched 20/21 by category and 21/21 by wording. Multilingual, delivery and brand tone passed 358, 27 and 66 cases. Clippy was unavailable locally. The native Windows checker still needs a rebuild. Windows builds and tests, UI automation, the QA server and deployment verification stayed on hold.

## Reported questions, emphasis and local samples on 12 December 2026

The English checker now uses statement word order in supported indirect questions. It checks inline speech for a matching pair of quotation marks on one line and preserves quoted terms. Repeated exclamation or question marks in a sentence can receive a tone suggestion when tone and punctuation are both enabled. The diplomatic request rewrite now ends in a single period even when the original deadline had multiple exclamation marks.

The shared fixture now has 75 cases. Package verification runs 85 examples per mode on Chromium, Firefox, Word and Docs, including preference switches and a second check after applying edits. All 680 combinations passed. The pairing extension passed its separate checks. Rust passed 39 tests and JavaScript passed 124. Multilingual, delivery and brand tone passed 358, 37 and 66 cases. The delivery set includes ten new regression examples.

Exact-span matching stayed at 88/89 and 46/48. The first set now counts one unmatched grammar edit because its frozen punctuation label asks for a comma after “asked” in “He asked where are you going.” The shared fixture verifies “He asked where you are going.” The second set still counts the narrower modal edit and expects a change to “Great news!!” without tone enabled. The original benchmark labels remain unchanged.

Source inspection showed that the practice sample and accepted inference previews could fetch a signed-in account's style guide. Both now request a local check. The explicit Check action can request a guide, and accepting a suggestion continues an existing guide review. The XAML parsed and source routing checks passed. Native Windows builds and tests, UI automation, the QA server, deployment and live editor checks remain unverified. Automatic review stopped a workspace search over a Visual Studio telemetry request. The search was left stopped.

## Undo dismissal and review recovery on 12 December 2026

Word can undo individual and group dismissals in reverse order within the current review. Restoring a suggestion preserves its chosen wording and attempts to restore its original inline mark after checking the paragraph. A late annotation response cannot change a later review. Navigation to a suggestion keeps the document list active. The pane drops stale results when hidden. If the checker worker fails or a request runs longer than 15 seconds, Word releases the pending review and starts a fresh worker on the next request.

The browser ignores delayed clicks from a previous card. Copy confirms success and keeps the review open until the editor changes. The previous code failed both regression tests.

All 132 JavaScript tests and 680 packaged checker combinations passed offline. The package check found all 16 Word control IDs referenced by the pane. The simulated Word tests covered pending requests, retries, annotation cleanup, permissions, stale edits and alternative wording. The keyboard and focus checks in the local QA page were updated but remain unrun. Windows builds and UI automation, the local QA server, deployment verification and live editor checks remain on hold.

## Companion recovery and validation on 12 December 2026

Gmail shows a pending check and asks for another click after a failed or timed-out reply. It checks draft identity before showing the retry prompt. Google Docs releases controls after an unanswered host or extension call. When an edit reply is empty, Docs verifies the resulting text before reporting success. Losing focus clears the old actions. A timeout after dispatch asks the writer to verify the document and never replays the edit.

Word and Docs discard malformed entries and avoid clipping emoji at the edges of suggestion previews. Browser alternatives exclude control characters, unpaired surrogates, redaction markers and oversized replacements. Package verification now compares browser policy and background scripts as well as content scripts against source.

The 142 JavaScript tests and all 680 packaged checker combinations passed offline. Recovery tests used simulated editors and delayed callbacks. Windows and live host verification, the local QA server, UI automation and deployment remain paused.

## Windows text scaling and accessible draft review on 12 December 2026

The draft outline has its own theme brush. Its contrast against the editor increased from 1.35 to 3.73 in light mode and from 1.77 to 4.35 in dark mode. Contrast themes use the system window text color and keep the editor on a single native text layer. The review uses a static status instead of a moving progress bar when motion is disabled. The suggestion card uses one guarded fade.

The editor and review pane now stack based on available width and Windows text scale. Shortcut modifiers and the key field follow the same approach. The compact review shortcut stays available when all suggestions are dismissed and routes focus to the restore action. Draft actions check the current card and page so a delayed activation cannot target a previous selection.

The offline source audit in apps/qa/verify-workspace-source.ps1 checked 123 control labels, 86 event handler references, six page headings, six live statuses and ten color combinations. A separate calculation covered 216 combinations of available width and text scaling from 100% through 200%. Both PowerShell files parsed. These checks do not establish compilation, actual rendering, keyboard focus or spoken output. The compact layout focus scenario was added to the pending automation script. The Windows build, native UI checks, QA server, deployment and installed editor runs stayed on hold.

## Native and web checker comparison on 12 December 2026

The native Rust interface and release Wasm checker returned identical complete responses for 1,136 local requests. The opt-in test and reproduction instructions are in engine/evaluation/README.md. It exercises the Rust interface in the test process. Windows DLL loading remains unverified.

Fixed-language review now excludes fenced code and quoted reply lines. Consistency and selection review share the same fence handling. Two regression tests failed before the fix and passed afterward. They cover mismatched markers, unclosed fences, emoji offsets and LF, CRLF and CR line endings. Organization terminology was tested inside and after protected blocks.

Automatic language detection recognizes more short invitations and schedule notices. Both modes matched 87 of 89 exact first choices on the English set and 46 of 48 on the transfer set. Neither flagged any of the 100 combined control passages. The four differences are the apostrophe in “Let's”, indirect question word order, a narrower edit to “could of” and keeping doubled emphasis with tone disabled. The fixtures and expected labels in the two evaluation sets stayed unchanged. These are synthetic regression scores.

All 41 regular Rust tests, the separate comparison, 142 JavaScript tests and 736 packaged cases passed. The rebuilt Chromium, Firefox, Word and Docs packages use the same release Wasm. Multilingual checks passed 358/358, delivery 37/37 and brand tone 66/66. Style matched 21/21 expected wordings and 20/21 categories because “look forward to meeting” is supplied by grammar. Windows builds, UI automation, the QA server, deployment and live host checks remain on hold.

## Modal verbs and indirect questions on 12 December 2026

The checker handles negated modal verbs, common missing apostrophes and intervening adverbs, including “shouldn't of went” and “could of easily taken”. Disabling punctuation also suppresses spelling suggestions for missing modal apostrophes. Indirect questions support “how much”, “what time” and other short phrases. The checker can correct word order and tense together. The 36 additional everyday examples include protected text, valid uses of “of”, direct speech and mixed errors.

The English evaluator now reports complete passage wording alongside the original exact category and span scores. Both language modes matched 86/88 and 47/48 passages with errors and flagged none of the 100 controls. The strict results remain 87/89 and 46/48 edits. The smaller “of” edit produces the same full sentence. The three remaining differences are “Let's” instead of “Lets”, indirect question word order instead of a comma, and keeping “Great news!!” when tone review is off. Neither reference set was modified.

All 41 regular Rust tests, 142 JavaScript tests, 1,208 native and Wasm response comparisons and 1,024 packaged checks passed offline. Multilingual checks passed 358/358, delivery 37/37 and brand tone 66/66. The release checker was rebuilt for the browser, Word and Docs packages. Windows application and installed host checks remain pending.

## Browser review continuity on 12 December 2026

Ordinary rich text reviews now retain choices and dismissal history across an accepted correction when a fresh result matches the expected text, DOM runs, field and policy. Reconciliation uses the rule, original text and adjusted UTF-16 start. It looks up the chosen wording in the new alternatives. A replacement that disappeared cannot keep a new suggestion hidden. Fresh input cancels pending decisions. No history is written to storage.

Moving the caret within an unchanged line preserves review state in ordinary editors. Text inputs and textareas recheck permission before reading the current line. A different line starts a new review even when the wording is identical. Gmail still requires an explicit request after editing and Slack retains its composer checks.

Ten new simulated browser cases passed, including repeated occurrences, deletion, stale controls, programmatic edits and permission revocation. All 45 browser tests, 152 total JavaScript tests and 1,024 package cases passed offline. The Chromium and Firefox bundles were rebuilt. Installed editor behavior, real browser Undo, Windows builds, UI automation, the QA server and deployment remain unverified for this revision.

## Windows draft dismissal history on 12 December 2026

Undo last dismissal restores the latest remaining occurrence, selects its card and keeps the current filter when possible. Restore all appears when more than one suggestion is dismissed. The compact review shortcut targets the undo action when every suggestion is dismissed. Rechecking drops decisions for missing suggestions or changed wording, source, category or rule. The selected replacement survives changes to candidate order and offsets after accepted edits.

The isolated in-memory decision check passed 128 assertions across eight variations of replacement length and dismissal order. The source audit checked 124 control labels, 87 handler references, page headings, live status attributes and ten contrast pairs. Four edited C# files and the updated automation script parsed. Three regression tests and an expanded keyboard focus scenario were added for the pending Windows run. No Windows app build, native UI automation, QA server or deployment was run.

## Browser permissions and offline package verification on 12 December 2026

The popup checks the site decision displayed before requesting access. An exclusion made while the permission prompt is open cancels activation, including when storage events arrive late. Read failures offer a retry and failed saves reload the stored state. The content script verifies host permission through a text-free message before capturing a field, rechecking an analysis result or performing a correction. The background process checks the sender, site and current permission again before and after checker startup.

In a separate working copy, all 60 simulated browser tests, 167 JavaScript tests overall and 1,024 packaged checker cases passed offline. Six intentionally stale copies were rejected across the browser, Word and Docs packages. The Windows source checks passed for 124 labels, 87 event references and ten contrast pairs. Live browser and installed editor tests, the Windows build, native accessibility and UI testing, the QA server and deployment remain pending.

## Offline review continuity and English checks on 12 December 2026

The continuation started from a clean checkout at `157dc15`. That revision already contained the browser permission and package checks above. No separate patch or stash was present. The earlier release results describe previous builds.

### Implemented in source

- Windows draft review reuses the filtered suggestions for navigation and painting. It checks the current analysis, text, revision, preferences, visible list and chosen wording before applying a delayed batch. Invalid UTF-16, embedded nulls and batches with no net change leave the draft and its decisions intact. Moving between suggestions no longer replays the entrance fade.
- **Restore all** returns to the last dismissed card across Windows, the browser, Word and Docs. The browser shortcut is **Alt+Shift+A**. Word restores cards and consistency groups together, keeps their chosen wording and removes late marks after a focus change. Docs ignores detached controls and expired pairing replies. A stalled clipboard request offers manual copy in Docs.
- Browser review checks site access on caret movement, rejects malformed site lists and recognizes special hosts with a trailing dot. A missing extension reply releases the controls. An abandoned activation cannot resume setup after a late reply. The permission prompt itself has no timer. The in-page card emphasizes the proposed wording, wraps actions and prefers space outside short fields. Scroll and resize share a pending animation frame. Shared review animations respect reduced motion and forced colors.
- Rust now considers connected pronouns when correcting negative contractions and short replies. Agreement keeps the original apostrophe style. Added 33 everyday cases covering missing apostrophes, modal and perfect verbs, coordinated subjects, subjunctives and protected text. The Rust fixture test rechecks the corrected sentence in both language modes. Neither synthetic benchmark was relabeled.
- Organization guides tokenize terms once per request, select disjoint matches by priority and convert winning byte ranges to UTF-16 in document order. Added a native interface regression for overlapping terms, emoji offsets and the 128-term cap, plus two guide workloads in the Wasm latency script.

### Verified offline in this checkout

- The isolated command in `apps/qa/README.md` passed 143 tests on each of three consecutive runs with Node 24.13.0. It excludes server and compiled-engine tests. Simulated hosts exercised delayed responses, restoration, loss of focus, permission changes, stale controls, fallback copying and list-only Word review.
- The Windows source audit passed 124 control labels, 87 handler references, six headings, six live statuses and ten contrast pairs. Both PowerShell scripts parsed. Thirteen changed JavaScript files and five stylesheet combinations parsed. Static checks resolved control references across five companion pages and checked 30 light and dark color pairs. The shared English fixture has 150 distinct, well-formed rows, including 51 unchanged controls.
- Browser email masking matched the starting revision on 12,000 generated inputs. In a local 21-run comparison, median time on a 4,096-character word fell from 24.50 ms to 0.004 ms. With an invalid domain at the end it fell from 23.55 ms to 0.023 ms. A 3,700-character sample with 100 addresses increased from 0.058 ms to 0.087 ms. These timings cover masking alone.
- An independent JavaScript model of the guide range algorithm matched a linear reference on 2,000 generated inputs, including 400 capped cases and 200,000 local overlap probes. This checks the algorithm separately from the Rust implementation.

### Still to verify

Rust, Cargo, the local release Wasm and the .NET SDK were unavailable here. No tools or packages were downloaded. Run the Rust tests and formatting checks in an equipped offline checkout, rebuild the checker and companions, then repeat native/Wasm parity, packaged examples, correction evaluations and latency measurements. There is no new accuracy score or measured Rust speedup for this revision.

The Windows build and tests, UI automation, local QA server and deployment checks remain on hold. Windows rendering, live browser editing and Undo, installed add-ins, account flows, multiple display scales and assistive technology still need verification. No live document or account was accessed.

## Isolated editing and checker verification on 13 December 2026

Continued from `a7e258c` with a clean working tree. The commands for the isolated checks are in `apps/qa/README.md`.

### Fixed after reproducing

- Windows document review could list or plan a replacement that split an emoji. Rewrite previews could include an embedded null or broken UTF-16. The document, draft and preview models now share text validation with the managed checker client. Added Windows regression tests as well as an independent in-memory check of the editing models.
- Word could dispatch overlapping edits in a batch, split an emoji in a generated edit or throw on an incomplete paragraph snapshot. It now validates the full batch against each tracked paragraph before calling Word. Adjacent edits, deletions, shuffled input and tracked edits still work in the simulated host.
- A stalled checker load could leave subsequent requests waiting indefinitely. The shared loader now times out after 12 seconds and retries on the next request. It checks required exports, memory and interface version before caching a checker. The bridge releases earlier allocations if a later allocation fails.
- An empty English benchmark label could stall the lookup loop. Invalid labels now fail immediately. The evaluator and input checks share the same range and substitution functions. The gold labels and scoring rules are unchanged.

### Verified offline

- The documented Node 24.13.0 selection passed **171 tests on each of three consecutive runs**. The suite blocks unmocked global fetch and TCP connect and listen calls. Source checks cover the browser permission retry, simulated Word and Docs actions, Word module list, five companion pages and the combined Docs sidebar module. The sidebar syntax check uses an empty placeholder for the compiled binary.
- For each of 1,000 generated Word batches, the adapter matched a direct text substitution and rejected an overlapping variant before the first host sync. The cases vary paragraph count, edit order, tracking, emoji, combining marks and replacement length. Simulated checker exports with real WebAssembly memory exercised growth, invalid output, allocation failures, timeouts and late replies.
- Direct handler tests used local streams, simulated upstream responses and an in-memory SQLite database. They exercised access restrictions, response limits, concurrent estimates and recovery, report retry, revocation, recipient scope and expiry.
- PowerShell 7.7 ran **598 assertions** against the actual draft and document model types and the suggestion record compiled in memory. These included 72 combinations of selected wording and dismissal order, rejected batches, stale previews and redacted text.
- Parsed 192 C# files, 24 PowerShell scripts, 12 Windows XML files, 86 JavaScript files and five stylesheet combinations. The Windows source audit passed for 124 labels, 87 handler references, six headings, six live statuses and ten contrast pairs. Thirty companion color pairs passed the static contrast checks.
- Verified 141,099 sorted dictionary entries and their region bytes, 150 everyday examples including 51 unchanged controls, and label ranges in 156 held-out and 80 transfer passages. These are input checks only.

### Still to verify

Rust, Cargo, the release Wasm and the .NET SDK remain unavailable in this checkout. No tools or packages were downloaded. Run Rust tests and formatting, rebuild the native and Wasm checker and companion packages, then repeat parity, accuracy, latency and packaged checks in an equipped offline checkout. There is no new correction score or engine timing. The citation service tests also need their local dependencies.

The Windows build and integrated tests, UI automation, local QA server and deployment remain on hold. The managed checker boundary and new Windows test methods still need the full build. Rendering, motion, keyboard and screen reader behavior, live editing and Undo, installed add-ins and account flows remain unverified. No live document, editor or account was used.

## Launcher timing, checker responses and Word cleanup on 13 December 2026

Continued from a clean working tree at `d0b783b`. The commands for this pass are in `apps/qa/README.md`. The earlier entries describe their own revisions.

### Implemented

- Separated the Windows launcher's animation timing from drawing. With motion disabled, a check that ends within 320 ms now retires the busy indicator immediately. The typing deadline and the later idle deadline are scheduled separately. With motion enabled, the accessible name follows the busy state even during the last frames of the animation. The launcher stops requesting frames while idle.
- A narrow Windows review pane gives the suggestion picker its own row and places the arrows and position count below it. It recalculates the layout when text scale or available width changes.
- The managed checker parser rejects ambiguous ranges, repeated occurrence IDs, incomplete metadata and mismatched guide responses before review. New field snapshots, focus invalidation and shutdown cancel obsolete guide lookups. A failed cancellation callback no longer stops subsequent work. Automatic checks of the built-in draft still use the local engine only.
- Word groups annotation cleanup by paragraph, rechecks ownership after the host read and falls back to individual paragraphs if a batch fails. Unconfirmed IDs cannot trigger deletion of unrelated marks. Annotation creation indexes each paragraph's findings once and keeps the existing 24-mark limit.
- Rust uses the same negative auxiliaries in statements and inverted questions. This protects the base form in questions such as “Mustn’t she have a key?” and allows a correction in “Why won't he goes home?” Added a combined agreement and apostrophe rule for a sentence-leading pronoun, with grammar, punctuation and personal dictionary controls. Added 17 everyday cases, including seven unchanged controls. The English evaluation labels are unchanged.

### Verified offline

Each of three consecutive runs on Node 24.13.0 and PowerShell 7.7.0 passed the following checks.

- **175 isolated JavaScript tests**. With 24 marks spread over 1, 2, 4, 8 or 24 paragraphs, simulated Word cleanup fell from 48 host syncs to two in every layout. Missing paragraphs, removed marks, ownership changes and ambiguous ID lists were exercised separately. This counts calls in the simulated host. Live Word latency remains unknown.
- **598 draft and document assertions** and **242 managed parser and queue assertions**. The parser initially accepted ten malformed cases. The revised checks also cover 100 cancellations, shutdown, transport failures and a throwing cancellation callback. The production managed parser and worker ran in memory with synthetic data and injected analysis callbacks.
- **594 synthetic replies** built from 236 English and 358 multilingual examples. JavaScript supplied the labeled ranges and expected text. Both Windows editing models reproduced that text from the parsed replies, including when the edits were presented in reverse order. This checks UTF-16 offsets, serialization and edit application independently of engine detection.
- **39,214 layout, placement and timing assertions**. The production calculations ran against widths from 160 to 2,000 effective pixels at seven text scales, four simulated work areas at five display scales, and synthetic clock values for reduced motion, typing, hover reversal and hiding.

The separate source audit parsed 193 C# files, 26 PowerShell scripts, 12 Windows XML documents, 87 JavaScript files and five stylesheet combinations. It checked 124 Windows labels, 88 handler references, six headings, six live statuses, ten Windows contrast pairs and 30 companion color pairs. All 167 everyday input rows are distinct and 58 are unchanged controls. The seven new combined-rule mappings agree with the expected examples in the source. These are static checks.

### Remaining verification

Rust, Cargo, rustfmt, the release Wasm, the .NET SDK and the citation service dependency were unavailable locally. No dependencies were downloaded. The new Rust rules and tests have not been compiled or run. In an equipped offline checkout, run Rust formatting and tests, rebuild the native and Wasm checker and companion packages, then run parity, packaged examples, accuracy and latency evaluations. There is no new accuracy score or measured Rust speedup.

The Windows application build, integrated test suite, UI automation, local QA server and deployment remain on hold. Native interop, actual rendering and animation, screen reader output, keyboard navigation, live editing and Undo, installed add-ins, real accounts and guide transport still need verification. The isolated runs used no network, live editor or user document.

## Windows build and launch repair on 13 December 2026

Continued from `e0428fd`. The user authorized official tool and dependency downloads, installation and a local build test. This supersedes the earlier build hold for this pass. The initial developer executable was absent. The launchers could not find the .NET SDK or Rust. The native build then exposed missing Microsoft linker and CRT libraries.

### Implemented

- Installed the .NET 10.0.405 SDK including Windows Desktop 10.0.16, Rust and Cargo 1.100.1, rustfmt and the Wasm target for the current user. Prepared the x64 MSVC 14.44 linker and CRT and Windows SDK 10.0.26100.9457 import libraries under the user's local TypeOn build tools directory. Restored NuGet dependencies for eight solution projects and the locked Rust dependencies. No machine-wide PATH change or installer deployment was required.
- Both root command files use Git Bash. Errors stay visible when launched without arguments from Explorer. The shell scripts now share per-user tool discovery, check the SDK and Rust commands, support cached offline builds, verify the desktop runtime, and report early nonzero exits. Use `--` to forward app options. `START-HERE.md` lists the commands and prerequisites.
- Applied rustfmt to the previous checker changes. The rules, examples and evaluation labels are unchanged.

### Verified locally

- The normal Windows Release x64 build worked from outside the repository. A non-incremental offline build recompiled the native DLL after removing the checker package's generated Release output. Direct Git Bash offline builds also passed. Final builds had zero warnings and zero errors. The app and test copies of the checker matched the Cargo DLL by SHA-256.
- The read-only checks passed in both shells. Missing tools, a missing desktop runtime and stale Rust source returned status 1. Invalid or conflicting launch options returned 2. The offline run command detected stale source, rebuilt and started a responding TypeOn window. Git Bash launch followed by a second command-file launch reused the same process. Checks used disposable profiles with checking off and closed the test processes.
- **219 Windows tests** passed, including real native DLL interop. Excluded the account, inference, connector, snippet import, shared draft, organization guide and content policy test classes that exercise services. **44 Rust tests** passed, including 1,308 equal native and Wasm responses. Rust formatting passed.
- Rebuilt Chromium, Firefox, Word and Docs packages offline. Each packaged checker matched the release Wasm hash and passed **178 examples in each of two language modes**. **182 JavaScript tests** passed with the network guard, including the packaged checker and real Wasm cases.
- The synthetic evaluations passed 358 multilingual cases, 37 delivery cases and 66 brand assessments. English exact-span results in both default and automatic modes were 88/89 on the original set and 46/48 on transfer, with one additional prediction on each. Final wording matched 86/88 and 47/48 respectively. Differences remain on `pu-26`, `pu-27` and `transfer-punctuation-6`. Style matched 20/21 labeled spans and 21/21 wording results. These are regression sets.
- In one local run with Node 24.13.0, release Wasm median and p95 times were 0.16 and 0.22 ms for the short paragraph, 4.01 and 9.60 ms for repeated typos and 8.19 and 9.53 ms for mixed edits. There is no same-machine before-and-after comparison. Local logs and evaluation reports are under ignored `evidence/build/`.

### Remaining verification

Startup and process responsiveness were checked. Visual layout and motion, screen readers, keyboard interactions, live editing and Undo, installed companion hosts, account and guide transport, and the service-backed tests still need verification. No desktop UI automation, QA server, signing, publishing or deployment was performed.

## Desktop and companion integration on 13 December 2026

Continued from `2c395d0` with a clean working tree. This pass used the approved tool and dependency downloads for PowerShell 7.6.11, citeproc 2.4.63 and the optional Playwright Core 1.66.0 test driver. The desktop and checker builds used cached packages. Local services used synthetic fixtures on loopback. The TypeOn desktop review ran with a separate profile and external checking disabled. No live account, personal document, installed add-in or production deployment was used.

### Implemented

- Reproduced a compact writing desk bug in the real Windows window. Selecting Grammar showed one suggestion but the shortcut still said “Review 2 suggestions”. The shortcut now uses the displayed count and focuses the selected filter. When the selected category is empty and others have suggestions, **Review all suggestions** opens All. With every suggestion dismissed it still goes to **Undo last dismissal**.
- Added a draft-only QA mode and expanded the Windows review script to check resizing, category changes, empty filters, keyboard focus and recovery. The native test editor now runs the actual DLL and Windows edit host on its own text field, with no system-wide typing or clipboard operations.
- Added a loopback-only Node test preload alongside the existing no-network preload. The browser test runner starts the local review fixture, drives a disposable browser profile and closes both on exit. The fixture uses a simulated clipboard for plain text fields, which intentionally support Copy only. Reproduction instructions are in `apps/qa/README.md` and `apps/windows/qa/README.md`.

### Verified locally

- The final offline Release x64 build had zero warnings and zero errors. **305 Windows tests**, **217 JavaScript tests** and **44 Rust tests** passed. The JavaScript run included citations and the service tests. Direct checks rejected non-loopback fetch, external TCP and unspecified or wildcard listeners. Rust formatting passed. All 1,308 native and Wasm responses matched. Each of the four packaged checkers passed 178 examples in each of two language modes.
- Light, dark and system theme runs passed on the Windows desk. The automation observed the workspace resize from 731 to 1,350 physical pixels and back, exercised the fixed shortcut, accepted and restored edits, checked dismissal focus, ran live draft checking and verified incomplete account input fails locally. The native test editor corrected only the second matching word after an emoji, restored the exact original through one Windows Undo, and rejected duplicate and stale actions, read-only controls and password fields. It needs foreground focus. A hidden test process failed that precondition and the documented foreground run passed.
- Chrome and Edge each passed light, dark with reduced motion, and forced-color checks. Packaged Word and Docs panes fit 240 and 300 CSS pixels at 100%, 150% and 200% text size. Checks covered restored focus, the browser card's motion setting, keyboard dismissal and acceptance, preserved bold formatting, browser Undo, field exclusion, a narrow card and line-specific Copy in a textarea. Office, Apps Script and extension services were simulated.
- PowerShell 7.6.11 and Windows PowerShell 5.1 each passed **24 deployment fixture checks** using generated payloads, temporary keys and isolated directories. The local model checks also passed 39,214 layout and timing assertions, 598 editing assertions, 242 managed checker assertions and 594 cross-runtime fixture comparisons. The workspace source audit passed. Logs are in the ignored `evidence/build/` directory.

### Remaining verification

The outstanding live checks include installed extensions and add-ins, third-party editors, real account and managed guide transport, spoken screen reader output, physical multi-display and text-scale changes, and end-to-end frame timing under load. The previous English regression differences are unchanged. Test certificates and dummy releases do not establish production signing or deployment readiness.

## English questions and offline integration on 13 December 2026

Continued from `b909dfb`. This pass used installed tools and cached dependencies. All documents, accounts, access keys and websites used for integration checks were synthetic. No download, user browser profile, external service or deployment was involved.

### Implemented

- The Rust checker now handles pronoun agreement in direct questions, more base verbs after auxiliaries, missing apostrophes, perfect tenses and word order in reported questions. A sentence-initial correction can include capitalization when punctuation is enabled. “It is late. do she needs help?” becomes “It is late. Does she need help?” in one batch.
- Added guard cases for coordinated subjects, conditional phrasing, commands, quotations, code, personal words and disabled categories. Tests protect valid uses of “found a company”, “saw wood” and “left-click”. The direct agreement rule requires a short question ending in a question mark and a single recognized pronoun. Automatic detection skips a redundant English evidence scan when its threshold is already met.
- Extended the Windows review check to verify both question edits and restore the exact original with one Undo. Added an unpacked Edge check in `apps/qa/verify-extension.mjs` and expanded the optional desktop path in `services/preferences-sync/Test-Sync.ps1` to cover the guide management commands across service restart. Reproduction steps are in the corresponding QA and service READMEs.

### Verified locally

- The offline Windows Release build completed with zero warnings and errors. Both root launchers passed their read-only checks in Command Prompt and Git Bash. The Cargo, app, test editor and test DLL hashes matched. **305 Windows, 217 JavaScript and 45 Rust tests passed**. Rust formatting passed and all **1,426** complete native and Wasm responses matched. Rebuilt Chromium, Firefox, Word and Docs packages each passed **237 examples per language mode** in default and automatic mode, including rechecking corrected text.
- Rebuilt the previous release Wasm locally and replayed the same sentences on both builds. Both modes retained the expected wording for all 167 prior everyday examples. Two explanations for missing apostrophes changed. The 59 added examples include 37 corrections and 22 unchanged controls. Each mode improved from 24/59 to 59/59 on these targeted cases, fixing 35 misses. This is a regression check on selected examples.
- The separate English evaluations had unchanged outcomes in both modes. Exact spans matched 88/89 and 46/48, with one extra prediction per set. Wording matched 86/88 and 47/48. The labels still differ on “Let’s”, indirect-question word order and repeated exclamation marks. The transfer modal correction uses a smaller span for the same result. Style matched 20/21 spans and 21/21 wording results. Multilingual, delivery and brand assessments passed 358/358, 37/37 and 66/66 respectively.
- System, light and dark Windows review checks passed, including the two-edit batch and Undo. The native editor passed selection, correction, Undo and protected-field checks. Chrome and Edge passed the simulated host checks in light, reduced-motion dark and forced colors.
- Edge loaded the unmodified unpacked package with no granted origins, registered content scripts or saved settings. A second temporary profile used a copy with a static grant restricted to 127.0.0.1. The real popup page, injected script, service worker and Wasm enabled one origin, corrected a question, supported native Undo and denied access on another port and after exclusion. The original distribution was untouched.
- PowerShell 7 passed **18** desktop sync checks against the Release service on loopback. A preview remained private, publication survived restart with Unicode text intact, and a reader saw the update and rollback recorded as a third revision. Offline edits, conflict handling, account switching and sign-out passed. The service-only variant passed seven checks. Five additional shared-snippet checks passed, including live membership revocation.
- Compared release Wasm with `b909dfb` using Node 24.13.0. Eleven paired runs alternated order with 21 samples per workload. Medians of run medians in milliseconds went from 0.16 to 0.16 for the paragraph, 3.87 to 3.95 for repeated typos, 8.58 to 8.61 for mixed edits, 5.31 to 5.33 for clean text, 4.32 to 4.35 for overlapping guide rules and 6.07 to 5.87 for mixed languages. Results varied across runs. There is no consistent speed improvement. Logs and comparisons are under ignored `evidence/build/`.

### Remaining verification

The headless test does not exercise the toolbar or an interactive grant or denial. Chrome did not register the unpacked worker in the local command-line trial. Chrome and Firefox installation, live Office and Docs add-ins, other editors, real sign-in and managed service transport, screen reader speech, physical display changes and end-to-end frame timing under load remain open. A fresh independent writing corpus was unavailable offline. Production signing and deployment are unverified.

## Windows review, relaunch and performance on 13 December 2026

Continued from `cb23bb6` with a clean working tree. The only downloads in this pass were approved development tools from Microsoft and Rust. The VC 14.44 CRT header package matched the installed Visual Studio manifest's SHA-256. The Windows SDK C++ 10.0.26100.9457 package passed Microsoft and NuGet signature verification. The headers went under the per-user TypeOn build tools directory. Rustup added the matching Clippy component. Builds and checks used cached dependencies, synthetic text, temporary profiles and local services on loopback.

### Implemented

- Fixed Escape in the launcher hosted by the WinUI dispatcher. Added dialog key handling for Tab, Shift+Tab and Enter. The standalone Ctrl+Shift+F7 card puts a multiple-suggestion picker ahead of the action buttons. It was previously hidden under More actions. The keyboard hint and singular suggestion count now match the controls.
- A checked, current paragraph with suggestions can open a populated launcher card immediately. Pending checks, Notepad document capture and workspace pages retain their entrance. The launcher reuses layout only while display bounds, DPI, contrast, compact or expanded state and actual dimensions match. Closing avoids redundant control reparenting.
- Reproduced a repeat launch that left another profile in front. A four-byte mapping identifies the process for the requested profile in this Windows session. A duplicate launch checks the session and executable path before asking Windows to transfer foreground permission to that process. The existing event still works when the mapping is unavailable. The mapping contains no draft data.
- Added isolated keyboard and idle probes, strengthened the typing and review scripts, and enabled the DXGI probe to build with the per-user toolchain. The QA app option limits field lookup to the test editor. Traced tests also check the editor process ID. The review probe now samples the selected suggestion's wording in the list and checks focus on the native field after dismissal.
- Simplified seven nested Rust conditions and removed a redundant UTF-8 string slice in the punctuation scan. Formatting and strict workspace Clippy checks passed. All 45 Rust and 217 JavaScript tests passed. The 1,426-case Wasm output had the same SHA-256 before and after the cleanup, and every native response matched Wasm. Rebuilt Chromium, Firefox, Word and Docs packages each passed 237 examples in both language modes.
- Replayed all eight evaluation reports after the Rust cleanup in `3c9a6e9`. The two English sets in both language modes, style, multilingual writing, delivery and brand tone matched the previous reports after excluding the rebuilt binary's hash. These are the same regression cases used in the preceding entry.
- The focus worker now keeps its 100 ms foreground and permission checks while reducing repeated UI Automation lookups after two seconds of input inactivity. The system supplies the age of the most recent input without its contents. Focus, selection, edits and new underline requests wake the worker immediately. A movement without an event still refreshes on the third poll, inside the overlay's 500 ms expiry.

### Desktop checks and measurements

- The offline Release build finished with zero warnings and errors. Command Prompt and Git Bash passed both root launcher checks. The app, test editor and tests had the same native DLL hash as the Cargo release. **306 Windows tests passed**, including idle geometry refresh and moving to a protected field. The local models passed 598 draft, 242 checker and 39,214 layout and timing assertions. Both Windows editing models matched 594 synthetic JavaScript replies. The workspace check covered 124 labels and 88 event handlers.
- System, light and dark UI Automation checks passed. Compact width went from 731 to 1,350 pixels and back. Relaunch restored the original window, unsaved text and two suggestions. An independent profile still opened when its activation mapping was deliberately blocked. Both the launcher and Ctrl+Shift+F7 paths passed suggestion navigation, alternatives, Escape, one correction, focus return and native Undo with a second draft unchanged. Native editing also passed UTF-16 selection, duplicate, stale and protected-field checks.
- The DXGI run measured 24 warm launcher clicks at 1920 × 1080, 125% scaling and about 60 Hz. With two concurrent local Wasm workers, the 95th percentile from click to readable wording went from 538.549 ms after the Escape fix to 163.001 ms after the opening changes. The run with app logging disabled measured 158.943 ms. Both optimized runs showed all 24 suggestions and restored editor focus 24 times. Neither had a sample within 100 ms. The readability test required 90% of the reference glyph edges to reach 4.5:1 contrast.
- A separate scripted translation presented all 150 requested positions in both optimized runs under checking load. There were no missed intervals or coalesced frames. The measured refresh interval was 16.652 ms. The 95th percentile presentation gap was 18.446 ms with tracing and 18.260 ms without it. This exercise covers one display and a scripted movement.
- Two typing runs alternated checking off, on, on and off. Each included 72 keystrokes per mode. The first run measured 21.327 ms off and 32.925 ms on at the 95th percentile from key to visible glyph. The repeat measured 35.557 ms off and 32.958 ms on, with two coalesced frames while off. The 5 ms overhead target is not consistently verified. Underlines painted within 250 ms for 69/72 and 72/72 checks, with 95th percentiles of 206.384 and 200.119 ms. Neither disabled run attempted text reads.
- With the foreground synthetic editor unchanged for five minutes, the assistant used 4.109 CPU seconds over 300.634 seconds before the polling change and 1.547 over 300.581 seconds afterwards. That is 1.367% and 0.515% of one core. Both runs read one paragraph before measurement and made zero further paragraph read attempts. The final working set grew from 155.30 to 166.21 MiB. A separate 20-second paused smoke test made no reads. These are process measurements on one machine with diagnostic tracing enabled.

### Windows PowerShell compatibility

- Fixed Windows PowerShell 5.1 parsing of conditional report properties and made missing measurements serialize as JSON null. Reproduced a missing process exit code with redirected output using a test process that exited with code 7. Retaining the process handle yielded the correct code. The scripts now check fixture exit status, and the review script waits for redirected load data to finish writing. Replaying saved measurements in both 5.1 and 7.6 reproduced the same results. Both keyboard paths passed on the rebuilt app.
- On that build the 5.1 review run reported 169.677 ms to readable content at the 95th percentile. All 24 clicks showed readable suggestions and all dismissals returned to the editor. One click reached 100 ms and four captures were coalesced. The separate translation presented all 150 positions with no missed intervals. The two background workers checked 611,526 paragraphs and covered both measurements. The first 5.1 typing run showed 32.563 ms off and 32.896 ms on with 72/72 underlines within 250 ms and 205.492 ms at the 95th percentile. Test logs and raw measurements are under ignored `evidence/build/`.
- The final 5.1 typing run confirmed JSON null for the missing disabled-mode paint time. It measured 21.765 ms off and 32.818 ms on at the 95th percentile, with one coalesced frame while off. This 11.053 ms difference exceeded the 5 ms budget. Underlines reached 70/72 within 250 ms, with a 218.431 ms 95th percentile. Across all four runs 283/288 underlines met that deadline and two of four runs exceeded the typing overhead budget.

### Remaining verification

The 100 ms warm review target remains unmet. The typing overhead results varied across runs. More hardware and sessions are needed to characterize typing overhead, sustained memory use, wakeups, energy, actual animation during simultaneous typing and checking, 120 Hz and physical monitor changes. Keyboard and UI Automation checks do not establish spoken behavior in NVDA or JAWS. Interactive browser permission prompts, installed Chrome and Firefox extensions, live Office and Docs add-ins, other real editors, connected accounts, managed service transport, independent writing samples, release signing and deployment remain open.

## Windows review and typing responsiveness on 13 December 2026

### Implemented

- The launcher shows a prepared card with one visibility change and skips a second full layout and synchronous repaint. It paints the list first and draws each suggestion into a buffer so the original and replacement appear together. Standalone and inline cards keep their existing paint path. The launcher still clears the draft and suggestions when it closes.
- Focusing a nonempty draft reveals the launcher without starting the typing timer. During typing the busy dots stay still. A check that continues after the one-second pause animates when motion is enabled. Once the launcher is fully open, its animation timer repaints just the icon. Checks that finish before the first 15 ms tick no longer start a 320 ms animation after completion.
- The focus worker revokes old results immediately and groups text and selection events before it reads the field. Focus changes, disabling checks and shutdown interrupt the wait. Retained Notepad marks still require immediate validation. The paragraph checker counts time since invalidation toward its 100 ms delay so the same edit never waits for two full delays.
- The typing fixture can distribute keys across twelve parts of the display refresh cycle or type six characters per burst. It verifies the native text and measures the pixels of each new character independently. Underlines must follow a read of the same revision after the editor receives the last key before a pause. The 95th percentile includes missing observations in the sample count and stays unavailable when the rank cannot be observed. The first burst prototype added the capture timeout to the key interval. Moving frame capture inside the interval corrected that measurement error.

### Offline verification

- The Release build completed without warnings or errors. Both the CMD and Git Bash build and run checks passed. The app, editor and test copies of the Rust DLL matched the Cargo release. Windows passed 311 tests, including five new launcher and focus tests. Rust passed 45 tests and JavaScript passed 217 with networking limited to local test services. No correction rules changed in this pass.
- The local checks passed 598 draft, 242 checker and 39,214 layout and timing assertions. Both Windows editing models matched 594 synthetic replies. The source check covered 124 labels and 88 handler references.
- System, light and dark themes passed resize, review, Undo, Redo, live checking and relaunch with unsaved text in an isolated profile. The launcher and Ctrl+Shift+F7 both passed keyboard navigation, alternatives, Escape, correction, focus return and Undo with a second draft unchanged. The launcher test also required visible text in both suggestion rows and a change to each row after moving the selection. Native editing passed UTF-16 selection, duplicate, stale and protected-field checks.
- Windows PowerShell 5.1 and PowerShell 7.6 reproduced the saved summaries for ordinary typing, refresh sweeps, bursts and combined runs. Replay rejected truncated runs, repeated sample numbers, reversed input times and incorrect refresh slots. Missing-frame tests checked both sides of the 95th percentile cutoff.

### Display and typing measurements

These runs used a synthetic native field, DXGI desktop timestamps and one 1920 × 1080 display at 125% scaling and about 60 Hz. Each typing comparison used 72 keys per mode in four blocks with checking off, on, on and off. The disabled blocks made no paragraph read attempts. App tracing covers reported underline paints. The glyph measurements use displayed pixels.

- Before changing the busy animation, the refresh sweep measured 21.960 ms with checking off and 36.748 ms with checking on at the 95th percentile. With the dots held still, the same probe measured 22.306 and 21.676 ms. Ordinary typing measured 21.060 and 21.228 ms. Both runs with the animation change painted 72/72 underlines within 250 ms.
- The initial 32 ms text capture delay still allowed 33 and 30 reads in two 36-key blocks of six bursts. Sharing the 100 ms check delay reduced that to nine reads in each block, including setup. The first run with the longer delay had a median gap of 80.38 ms between keys. Fewer reads came with a longer wait for the final underline. The 95th percentile went from 159.190 ms to 233.897 ms across those two burst runs.
- For warm review, two local Wasm workers ran throughout each click test and the separate scripted movement. Earlier in this pass, 22/24 traced and 20/24 untraced clicks were readable within 100 ms. Their 95th percentiles were 104.683 and 111.344 ms. The preceding handoff recorded 158.943 ms and 0/24 with tracing off.
- The next pair of 24-click tests measured 92.643 ms with tracing off and 105.854 ms with tracing on. They reached 100 ms on 23 and 22 clicks respectively. Every click showed readable wording and returned editor focus. Both runs displayed all 150 scripted positions without missed intervals or coalesced frames.
- With the 100 ms capture delay, all 180 expected underlines across five comparisons painted within 250 ms. Three burst comparisons exceeded the 5 ms typing overhead target. In one repeat all five enabled samples over 26 ms were the first key after a pause. The fixture replaces the selection with the same six characters each time, which also exercises rechecking unchanged content. A trace showed local checks finishing in about 1 ms near the start of a 320 ms busy animation.

| Before the final animation change | Glyph p95 off / on (ms) | Difference (ms) | Coalesced frames off / on | Underline p95 (ms) |
| --- | --- | --- | --- | --- |
| Ordinary | 36.475 / 35.040 | −1.435 | 0 / 1 | 206.889 |
| Across refresh cycle | 33.164 / 32.065 | −1.099 | 1 / 0 | 212.943 |
| Six-key bursts | 23.352 / 32.523 | +9.171 | 1 / 1 | 233.897 |
| Six-key bursts repeated | 21.690 / 31.105 | +9.415 | 1 / 0 | 211.304 |
| Bursts across refresh cycle | 25.791 / 33.451 | +7.660 | 2 / 1 | 218.889 |

### Results after the final animation change

| Workload | Glyph p95 off / on (ms) | Difference (ms) | Coalesced frames off / on | Underline p95 (ms) |
| --- | --- | --- | --- | --- |
| Six-key bursts | 36.483 / 29.705 | −6.778 | 0 / 2 | 197.336 |
| Six-key bursts repeated | 21.981 / 32.016 | +10.035 | 0 / 0 | 205.681 |
| Bursts across refresh cycle | 21.090 / 21.306 | +0.216 | 0 / 0 | 212.131 |
| Single keys across refresh cycle | 21.782 / 22.791 | +1.009 | 0 / 0 | 214.365 |

- All 36 burst pauses produced underlines within 250 ms. The six active blocks made nine or ten field reads each. For the three burst comparisons combined, 216 keys per mode, the difference between the two 95th percentiles fell from 8.418 ms to 1.548 ms. First keys above 26 ms with checking on fell from 13/36 to 1/36. This is a diagnostic comparison on one machine. The repeat exceeded the 5 ms budget even without coalesced frames. Variation in the checking-off measurements makes the size of the effect uncertain.
- The final single-key sweep recorded all 144 characters and all 72 active underlines within 250 ms. The 95th percentile of scheduling error was 0.785 ms with checking off and 0.650 ms with it on. No frames were coalesced.
- The last untraced review run reached a 108.219 ms 95th percentile. All 24 clicks produced readable text, 19 within 100 ms, and all 24 dismissals restored editor focus. Two Wasm workers checked 614,019 paragraphs during the load test. The scripted movement displayed all 150 positions with two missed refresh intervals and a 19.072 ms 95th percentile presentation gap. The separate launcher keyboard check passed again. Raw timings and logs remain in ignored `evidence/build/` directories.

### Still open

The 100 ms warm review and 5 ms typing overhead targets need consistent results across sessions and hardware. Longer memory and energy measurements, wakeups, simultaneous live typing and animation, a 120 Hz display, physical monitor changes and spoken screen reader output remain unverified. Live extension permissions, hosted add-ins, other editors, signed-in accounts, managed transport, independent writing samples, signing and deployment remain outside this offline pass.

## External editor corrections and T3 Code on 13 December 2026

### Implemented

- Bounded Windows UI Automation paragraph expansion to the focused field. In the T3 Code (Beta) composer the provider expanded 41 characters of editable text to a 44-character paragraph that included neighboring UI. Its caret and Ctrl+A selection also ended one empty position beyond the last editable text node. The T3 adapter uses the writable textbox document and normalizes the empty end position. Offsets and replacements are checked against the current text in UTF-16 units.
- Hovering over a marked word opens the correction card. The underline remains transparent to clicks and drag selection. Overlapping hit targets are rejected. Clarity uses purple, grammar blue and spelling red, with system colors for high contrast.
- In verified T3 Code textboxes, **Copy and replace** puts the replacement on the Windows clipboard and uses a single paste. Clipboard history and roaming are disabled for this write. The action checks the foreground app, field identity, permissions, selection, text, clipboard contents and sequence before dispatch, then verifies the resulting draft. No Enter key is sent. A character-by-character test during development failed single-step Undo, so that approach is excluded.
- Standard writable Windows multiline EDIT controls can apply changes in the active paragraph. A native caret offset identifies repeated paragraphs. Full text and line boundaries are validated at review time, with native Undo and a 4,096-unit document limit. Unsupported replacement routes retain Copy where available.
- Without a connected ChatGPT account, Improve, Proofread and Shorten can preview local Rust suggestions. Improve uses supported corrections, Proofread limits changes to grammar, spelling and punctuation, and Shorten uses shorter clarity suggestions. Preview respects the writing options and personal dictionary. It reports missing checker files and oversized input. These actions do not generate free-form rewrites. The connected paths were left in place.

### Verified offline

- The Windows x64 Release build through `Build-TypeOn.cmd --offline` completed with zero warnings and errors. **323 Windows tests passed**, including 12 new tests for local previews, selection boundaries, native paragraph identity, ambiguous hover targets and refusal of blocked changes. A separate process without the engine DLL returned an unavailable result without a suggestion. Checker, draft, layout and workspace source checks passed.
- In a blank, unsent T3 Code (Beta) composer, TypeOn underlined all three issues in “We was ready. Use teh box in order to go.” The three hover cards matched their original spans. Clicking each fix changed just that span, reanalysis dropped from three issues to two, and one Undo restored all three. Both the suggested wording and the main button were exercised.
- Ctrl+A exposed the selection tools. Improve on the full selection produced “We were ready. Use the box to go.” Improving only the second sentence left the first sentence unchanged. In a two-line draft, both a full selection and the active paragraph preserved the first line and line break. The paragraph shortcut Ctrl+Shift+F9 and the Ctrl+Shift+F7 review window's Improve writing button both reached the local preview and applied it. Undo worked in one step. Changing either the draft or the selection before applying a saved action rejected the edit without changing the clipboard. Synthetic test text was cleared from the composer. Nothing was submitted. The clipboard was replaced with test text under the user's authorization.
- The real Windows EDIT fixture passed repeated-line correction, paragraph improvement, native Undo, stale caret, password and read-only checks. Both launcher and shortcut keyboard checks passed, including alternatives, Escape, focus restoration and second-draft isolation. The System theme draft check passed welcome, review, dismissal, bulk acceptance, Undo, Redo, live checking, reopen and unsaved-text preservation. Local traces are in the ignored `evidence/build/` directory.

### Limits and further verification

The paste route is limited to supported T3 Code process names and verified writable Chromium multiline textboxes up to 4,096 UTF-16 units. A larger composer can fall back to paragraph checking and Copy. This pass exercised T3 Code (Beta) on this PC with a disposable TypeOn profile. Other T3 releases, other custom or rich editors, larger live composers, remote accounts, spoken feedback and the earlier performance targets remain unverified in this pass.

## Long drafts and Windows editor compatibility on 13 December 2026

### Implementation

- The T3 adapter can now verify a draft up to 32,768 UTF-16 units. Beyond 4,096 units, the automatic checker gets a bounded excerpt around the caret or selection. Short paragraphs are kept whole. Long paragraphs are clipped at whitespace. The editor adapter keeps the full draft in memory to verify the exact target. A change outside the excerpt also invalidates a pending edit.
- On explicit Improve, Proofread or Shorten, the offline preview can process up to 24,000 UTF-16 units. Selected text and current-paragraph rewrites retain their original offsets even when the live check covers only a subset. Larger or unverified editors retain the fallback where available.
- Standard Windows multiline EDIT and plain-text RichEdit 50W controls support bounded native editing in longer documents. RichEdit reports CRLF through Windows text retrieval and counts a single CR for selection. Replacement now uses the editor's offset convention. RichEdit must report plain-text mode. Formatted controls remain ineligible for this replacement path.
- The build script checks the executable path before changing the normal Release output. A running copy from this checkout now produces an actionable message instead of a partial rebuild followed by DLL copy retries. Separate output directories remain available for testing.
- In keyboard review, Alt+Down explicitly opens the focused list. The first Escape closes the list and the second closes the review. The keyboard fixture waits for the launcher and underlines, then checks the order of the list and review events.

### Offline verification

- In a local WebView2 Chromium contenteditable textbox with a 5,916-unit draft and emoji before the targets, the previous character-by-character range lookup took 7,581 ms for three marks and 2,215–2,839 ms per selection. Direct text search with exact prefix validation took 46 ms for all three marks and 12–14 ms to prepare each selection in the repeat. A 23,377-unit draft with a repeated ending measured 134 ms for three marks and 40–43 ms per selection. All six original spans were selected correctly. These are individual fixture measurements, not end-to-end typing or popup latency percentiles.
- The Windows fixture exercised short and long EDIT and RichEdit drafts, four repeated matches after an emoji, edits on the second of two identical lines, multiline selection, paragraph improvement, one-step Undo and rejection after a caret move. The formatted RichEdit, password and read-only checks passed.
- The checker model passed 242 response and worker assertions and matched 594 synthetic JavaScript responses. The draft model passed 598 assertions and the layout model passed 39,214. The workspace source check passed. A transient failure in the two-profile check prompted a change to require both keyboard focus and foreground activation before exercising relaunch. The revised profile test passed in the separate build.
- In a blank T3 Code (Beta) composer, the rebuilt app marked all three issues near the end of a 4,901-unit draft and displayed the clarity popup. Selecting the entire draft and choosing Improve produced an exact 4,893-unit preview. “We was ready. Use teh box in order to go.” became “We were ready. Use the box to go.” The prefix was unchanged. Copy and replace was enabled. The test left the original text untouched until cleanup, restored the blank field, kept the clipboard unchanged and sent nothing.
- Both the launcher and keyboard shortcut routes passed the revised review test. It checked navigation, list expansion, Escape handling, a single accepted replacement, editor focus, Undo and isolation of a second draft.
- The root build detected the active Release executable before attempting to overwrite it. A separate output build succeeded while the tray app was running. After a normal Quit, `Build-TypeOn.cmd --offline` completed with zero warnings and errors. All 328 Windows tests passed, with none skipped. The final System theme desktop check passed, including resize, navigation, live review, bulk acceptance, Undo, Redo, profile isolation, repeat launch and unsaved draft preservation. `Run-TypeOn.cmd --offline` relaunched the regular profile. The rebuilt process responded and the floating launcher was visible.

### Remaining verification

The longer T3 Code trial stopped at preview to preserve the current clipboard. The previous short-draft trial verified paste and one-step Undo. Native Windows controls passed long-draft replacement and Undo using their own editing commands. Other T3 versions, formatted editors, spoken screen reader output, cross-machine timing targets and connected services remain unverified.

## Long paragraph corrections and English agreement on 13 December 2026

### Implementation

- Reproduced a missing underline near the end of a 5,613-unit paragraph in a Windows EDIT control. UI Automation had returned the first 4,096 units and the caret was outside them. Verified single-line and multiline EDIT and plain-text RichEdit 50W fields now check a section around the caret. The app reads the bounded active paragraph for mapping and verifies the paragraph, caret and exact range again before applying an edit.
- Explicit Improve keeps the full paragraph available even when automatic checks see only part of it. An active selection takes precedence over the paragraph. A second fixture reproduced a mismatch between the selection tools and Improve when selected text was past the initial cutoff. Both paths now use the original field offsets.
- The Rust checker handles additional count nouns and phrases with “most of”, “both of”, “one of” and “each of”. For example, it suggests “Most of the features are working” and leaves “Most of the app is working” alone. The rules require a sentence-initial subject with matching context. Added 17 shared examples and checks for quoted text, conditionals, coordinated subjects, UTF-16 positions and disabled grammar checking.

### Offline verification

- In the live T3 Code (Beta) composer, a 4,901-unit unsent draft showed spelling, grammar and clarity marks. The clarity popup replaced only “in order to” with “to”. Improve on a two-line selection at offsets 4,860–4,901 fixed all three issues and preserved the earlier text. One Ctrl+Z restored the exact original after each operation.
- With the updated Release checker, the popup in a 4,920-unit T3 Code draft replaced “feature” with “features”. The issue count went from three to two and returned to three after one Undo. The tests verified each temporary clipboard write against the expected short correction, restored the previous text in memory, confirmed the blank composer and sent nothing.
- The offline x64 Release build completed with zero warnings and errors. All 331 Windows tests and 217 JavaScript tests passed. Rust formatting and strict Clippy passed. All 46 ordinary Rust tests passed and the separate native and WebAssembly comparison matched all 1,460 responses. The rebuilt Chromium, Firefox, Word and Google Docs packages each passed 254 examples per language mode.
- The draft model passed 598 assertions, the checker model passed 242 and matched 594 synthetic JavaScript replies, and the layout model passed 39,214 assertions. The workspace source check passed. The two existing English regression sets retained 86/88 and 47/48 exact corrected passages in both modes. The three previously documented wording differences remain.
- The final native EDIT and plain-text RichEdit fixture passed correction, selected text, full-paragraph Improve, stale text, caret movement, Undo and protected-field checks. Launcher and shortcut keyboard review both passed. System theme desktop checks passed for resize, live review, bulk acceptance, Undo, Redo, profile isolation and keeping unsaved text on repeat launch.
- The previous normal tray process was absent at the start of this pass. Windows had no matching application crash event. The offline launcher check passed and the normal Release profile was started again. The process responded and its floating launcher was visible.

### Remaining verification

T3 Code (Beta) on this PC passed long-draft inline replacement and selection replacement with one-step Undo. Whole-draft Improve was verified through preview. This pass used short replacements to keep clipboard changes bounded. Other T3 releases, formatted rich text editing, live hosted add-ins, spoken feedback, sustained tray uptime and cross-machine timing remain unverified. The English examples are regression cases, not a measure of general accuracy.

## Whole-draft replacement and formatted Windows editing on 13 December 2026

### Implementation

- RichEdit 50W controls that report rich-text mode now use the Windows Text Object Model to verify editable character formatting. The test control exposed a protected word as writable through UI Automation. The native model correctly returned protected and denied editing. The adapter records eligible offsets and rechecks the live text, selection, protection and formatting before native replacement. It keeps no COM object between operations.
- The inline popup, review window and selected-text preview offer direct replacement within one verified editable run. Mixed formatting, protected ranges, embedded objects, unsupported replacements and unverified controls fall back to Copy where available. Whole formatted paragraphs remain copy-only in the paragraph rewrite tool. The 4,096-unit limit applies to a formatted selection and automatic checks require a complete paragraph below that limit. The native document limit remains 32,768 units.
- The idle measurement script now distinguishes reads during the measurement from reads during confirmed idle time. A change in the Windows last-input timestamp marks a run as interrupted without recording any key, pointer position or timestamp in the report.

### Offline verification

- On Windows 11 build 22631.6199, T3 Code (Beta) 0.1.16.0 accepted the exact local Improve preview for an entire 4,901-unit, two-line draft. The test verified the full selection, all three fixes, the unchanged prefix, the line break and the exact draft after a single Ctrl+Z. Both the initial and rebuilt Release runs passed. The probe restored the original clipboard text and cleared the unsent sample. Nothing was submitted.
- The native fixture checked mixed styles, a protected word, a selection moved to an identical word, a formatting change without a text change, color and font preservation, and exact RTF restoration after one native Undo. A separate WinForms process using RichEdit 50W 10.0.22621.1 displayed all three underlines. The popup offered Copy for a word spanning styles and Accept for a single bold, italic, dark blue word. Accept and selected-sentence Improve both preserved formatting and passed full RTF comparison after Undo.
- The root offline Release build finished with zero warnings and errors. All 333 Windows tests passed. Keyboard review through the launcher and shortcut, desktop resize, Undo and Redo, repeat launch, unsaved text and profile isolation passed. The local draft, checker, layout and workspace source checks passed.
- A five-minute isolated run stayed responsive, but the trace showed popup and selection activity. Two subsequent 45-second runs had no intervening Windows input. With checking enabled, the process used 1.617% of one core, went from 153.98 to 160.77 MiB working set and made one paragraph read during measurement. With checking paused, it used 0.103% of one core, went from 140.56 to 140.21 MiB and made zero reads. These are short measurements on this PC. They do not establish a long-term memory trend or a power budget.
- The previous normal tray process was absent again at the beginning of this pass. There was no matching Windows crash event. After the launcher freshness check passed, the Release executable started directly with the normal profile and no test arguments. The process responded and the floating launcher was visible.

### Remaining verification

The cause of the earlier tray exits is unknown. Extended normal-profile uptime across sessions, other T3 releases, other rich text providers, broader timing measurements, spoken screen reader output, hosted add-ins and connected account services remain unverified. All tests in this pass used local resources.

## Tray recovery, safe exit and review timing on 13 December 2026

### Implementation

- Removed the retry limit that left the notification icon missing after roughly a minute of failed attempts. TypeOn now retries after 1, 2, 4, 8, 16 and 32 seconds, then once a minute until registration succeeds or TypeOn closes. Taskbar recreation resets the delay. Reopening the same profile refreshes the icon even when Windows missed a taskbar notification.
- Closing the host window can leave TypeOn running while the floating launcher is available during a tray outage. Preferences → Appearance and launcher now shows the tray status and offers Quit TypeOn. This control and the tray menu share the same unsaved-draft handling. The build warning points to both paths.
- Opt-in local diagnostics record tray registration, closing, hiding, reopening and completed shutdown. The new lifecycle events carry no draft text. No background service or startup setting was added.
- When reopening a review with a prepared Windows list, TypeOn uses the existing window and falls back to the normal WinForms show path if it stays hidden. The first display still initializes the controls normally. An experiment that delayed layout of the suggestion rows had no measurable benefit and was removed.

### Offline verification

- A disposable TypeOn process started from this command host belonged to its Windows job. The job had the kill-on-close flag. The earlier tray processes were absent at the next session and no corresponding Windows application crash was found. Job cleanup is a plausible explanation. Those runs had no exit trace.
- The Windows test simulated 1,440 additional unsuccessful registrations at the capped delay and recovery on success. A separate test sent two taskbar recreation messages to its own TypeOn window, closed it to the tray, reopened the same profile and used the native menu's Quit command. It verified the clean exit code and shutdown trace. Explorer itself stayed running.
- The root Release build succeeded offline with zero warnings and errors. All 335 Windows tests passed. The native editor fixture passed EDIT and RichEdit corrections, long drafts, formatted selections, stale and protected fields, exact Undo and duplicate rejection. The draft model passed 598 assertions, checker and worker checks passed 242 and matched 594 synthetic JavaScript replies, and layout passed 39,214. The workspace source check verified 125 control labels and 89 handler references.
- The launcher and shortcut keyboard checks passed, including visible wording in both launcher rows, alternatives, Escape, exactly one accepted correction, focus restoration, Undo and isolation of a second draft.
- With tracing off and two local Wasm workers running, readable review text reached a 95th percentile of 106.155 ms before the change. The layout experiment reached 108.622 ms. Two runs reusing the existing window reached 91.555 and 105.193 ms, with 23/24 and 21/24 readable within 100 ms. All 48 clicks produced readable text and all dismissals restored editor focus. Each scripted movement displayed all 150 positions. These runs do not establish a consistent speedup.
- System, Dark and Light passed desktop resize, keyboard focus, live checking, navigation, bulk correction, Undo, Redo and Cancel with the exact draft intact. In System mode a second profile and a repeated launch preserved the original unsaved text. Save on exit wrote the expected title and exact text. The other two themes exercised confirmed discard in disposable profiles.
- The offline freshness check passed. Windows Explorer opened the root launcher with the offline option for the regular Release profile. The process was responsive, its floating launcher was visible, and Windows reported that the process was outside any job. A subsequent build correctly stopped before overwriting the active Release files and displayed both Quit routes.

### Remaining verification

Long-term normal-profile uptime, actual Explorer restarts and tray recovery during a prolonged real outage remain unverified. Warm popup timing still varies around the 100 ms goal. Verification on other machines, additional T3 Code versions, other formatted controls, spoken screen reader output, hosted add-ins and connected account flows remains open. This pass used local resources.

## Mixed corrections, inline popups and Improve on 14 December 2026

### Implementation

- The shared Rust checker now handles common verb forms in “I am also try to build”, “I want to fixed the errors” and “I have send the message”. It checks agreement in “This feature do not work”, statements and questions with counts, and phrases such as “a few problem” and “a some issue”. The spelling suggestion for “severel” now favors “several”.
- The rules use nearby words and sentence boundaries to limit guesses. Added 59 shared examples covering corrections and unchanged text, including quoted mistakes, compound nouns, coordinated subjects, questions and ambiguous verbs. Separate unit tests exercise code spans, line breaks, decimal counts and disabling grammar while keeping spelling enabled.
- A leading emoji no longer blocks a clarity review or becomes part of the replacement. When clarity would cover an independent vocabulary or fluency suggestion, TypeOn offers the smaller edits separately. The native editor fixture checks four individual corrections after an emoji and exact Undo after each.
- Added a repeatable Windows test for hovering over painted underlines and using both popup actions. It also exercises the selection arrow and the launcher's Improve writing action with only a caret. It uses a disposable profile, restricts reads to its test editor, checks window ownership before input and leaves the clipboard alone. The keyboard and timing fixture now waits until the center of the launcher can receive a click and rechecks it immediately before clicking.

### Offline verification

- The root Release build finished with zero warnings and errors. All 335 Windows, 217 JavaScript and 48 ordinary Rust tests passed, along with Rust formatting and strict Clippy. Native EDIT and RichEdit checks passed, including formatting, long text, protected fields, stale edits, duplicate prevention and Undo.
- Three consecutive runs of the new inline test passed on the final build. Each run hovered over “try”, “teh” and “in order to”, accepted each correction separately, then previewed and applied the selected text and the whole paragraph. Each of the five actions produced the exact expected text and one native Undo restored the original. The second draft was unchanged. The trace confirmed three inline edits, one selection and one paragraph application per run.
- Both keyboard paths passed navigation, alternatives, Escape, acceptance, focus restoration, Undo and second-draft isolation. The System theme draft test passed live checking, bulk edits, Undo, Redo, unsaved draft recovery, Cancel and save on exit. The tray test passed simulated taskbar recreation, reopening and clean Quit.
- Model checks passed 598 draft assertions, 242 checker and worker assertions, 594 synthetic JavaScript replies against both editing models and 39,214 layout assertions. The source check covered 125 labels and 89 handler references.
- Rebuilt the Chromium, Firefox, Word and Google Docs packages. Each passed 313 examples in each of two language modes. All 1,578 complete native and Wasm responses matched. Delivery passed 37/37, brand tone 66/66 and multilingual cases 358/358.
- In both English and automatic mode the two independent English sets matched 86/88 and 47/48 expected rewrites. None of the 100 unchanged controls were flagged. The style set matched all 21 expected wordings. One result, “look forward to meeting”, was classified as grammar where the set expects fluency. These are local test results, not a general accuracy estimate.
- With two local Wasm workers and tracing off, all 24 launcher clicks produced readable text and all 24 dismissals restored focus. The 95th percentile was 106.622 ms with 22/24 within 100 ms. All 150 movement positions appeared, with one missed refresh interval. Capture coalesced 56 frames during movement and none during the clicks.
- The previous regular process was still running about 19 minutes after its 13 December launch in a separate command session. Windows subsequently rebooted. After this build the offline freshness check passed and Windows Explorer opened the normal Release profile. The app was responsive with its launcher visible and Windows reported that it was outside any job. No startup setting changed.

### Remaining verification

The live T3 Code (Beta) checks on 13 December covered the popup, selection and whole-draft replacement with one Undo. The new Windows runs used the native test editor. The new checker still needs a live T3 Code pass. Consistent popup timing within 100 ms, extended tray uptime and actual shell recovery, other editor and machine combinations, spoken screen reader feedback, hosted add-ins and connected account flows remain open.

## Live T3 Code checks and faster review reopening on 14 December 2026

### Changes

- Local Improve includes vocabulary suggestions the checker already found. This fixes the mismatch where “Please utilize the template in order to save time.” offered two separate edits but Improve left “utilize” unchanged. Added three tests with a leading emoji. Improve combines both edits, Shorten applies only the shorter clarity wording and Proofread leaves that sentence alone.
- Improve, Proofread and Shorten now have tooltips and accessible help that describe the local action or identify ChatGPT before clicking. TypeOn chooses the description when it captures the selection. Existing account and permission checks remain in place.
- When a populated review reopens, the nested WinForms panels now wait until their children are visible to measure the layout. The first show, shell entrance and transitions to other pages keep their existing behavior.
- A successful paragraph replacement closed the preview but left its Writing tools panel on top of the editor. This kept the launcher hidden even after the checker had marked the next draft. A regression test reproduced the failure after all three underlines returned. On a confirmed edit the app now dismisses that panel after the preview closes. The callback verifies the same popup and page are still active, with no other tool or parent to return to. Copy, cancellation and unconfirmed edits do not take this path.
- Added a Windows PowerShell check for a live, blank T3 Code composer. It requires a supplied process ID, the focused T3 Code editor, this checkout's Release build and an empty clipboard. The selection check uses the same UI Automation COM interface as TypeOn. An earlier test process crashed when Windows PowerShell read a Chromium selection with the legacy managed wrapper. TypeOn stayed running. The test sample was verified and removed before retesting.
- The Windows test editor and T3 Code checks share popup targeting and preview checks. They reveal the launcher at its outer edge and verify the center is clickable. This avoids clicking the hidden portion while Windows is still reporting the full bounds.

### Offline results

- The Release build completed with zero warnings and errors and all 338 Windows tests passed. Both keyboard routes passed navigation, alternative suggestions, Escape, replacement, focus restoration, Undo and isolation of a second draft. The native EDIT and RichEdit fixture passed including formatting, long text, duplicate and stale edits, protected fields and Unicode ranges.
- With two local Wasm workers, the previous build reached 91.889 ms at the 95th percentile, with 23/24 warm clicks producing readable text within 100 ms. An experiment painting the list before activation reached 108.960 ms and 15/24. That change was removed.
- Grouping layout work reached 74.684 ms with tracing and 76.124 ms without it. All 48 measured clicks displayed readable text within 100 ms, and all dismissals returned focus. DXGI coalesced one frame during the traced clicks and none without tracing. The median time between preparing the card and focusing the list fell from 36.78 ms to 9.345 ms. Both movement tests displayed all 150 submitted positions with no missed refresh interval.
- In a six-key burst test across the refresh cycle the 95th percentile time to a visible character was 20.407 ms with checking off and 21.319 ms with it on. Each mode measured 72 characters. All 12 expected underlines appeared within 250 ms, with a 95th percentile of 218.782 ms. These measurements cover one Windows machine and display.
- The native test editor passed three hover corrections, each of Improve, Proofread and Shorten on the selection, and Improve writing on the full paragraph. Each action changed the exact expected text and a single Undo restored it. The leading emoji and the adjacent draft were unchanged. The trace confirmed all seven applications, no reads outside the fixture and the launcher returning about 42 ms after the paragraph edit was confirmed.
- The System theme passed live checking, resizing, focus, navigation, bulk edits, Undo, Redo, cancellation, exact save and repeat launch with an unsaved draft. The tray test verified simulated taskbar recreation, reopening and clean Quit.
- The final Release app passed eight changes in the live T3 Code (Beta) 0.1.16 composer on this PC with a disposable profile and again with the regular profile. It corrected “try”, “teh”, “in order to” and “utilize the template” individually using both the wording and Copy and replace. Improve, Proofread and Shorten changed only the selected last two sentences, leaving “Good news.” intact. Improve writing then updated the full paragraph without a selection. The test checked the expected clipboard text, replacement and single Ctrl+Z after every action. After the last Undo the launcher returned with all four suggestions. The test then confirmed the empty composer and clipboard. Nothing was submitted.
- The check rejected a non-T3 process ID and stopped on a separate run when the focused control did not match. The desktop was checked again for a blank, focused composer before retrying. The offline launcher freshness check passed and the regular Release process was responsive with its floating launcher visible outside the command session's Windows job.

### Still open

The timing runs cover warm reopening on one 60 Hz display and preceded the separate fix for closing Writing tools after a confirmed replacement. Cold starts, sustained typing on other hardware, additional T3 versions, other editor providers, spoken screen reader output, prolonged tray outages and actual Explorer restarts need separate verification. Hosted add-ins and connected account actions remain untested in this offline pass.

## Document review in Notepad and formatted paragraph edits on 14 December 2026

### Implementation

- Reproduced a missing Improve writing action in the Notepad launcher. All three suggestions were present, but the launcher opened document review without a handler for Improve. Successful document reviews now provide the action from the original editor context, including when the review refreshes after Accept. Inline popups remain focused on the individual correction.
- Reproduced a copy-only preview for an editable, uniformly formatted paragraph in the native RichEdit test. Paragraph Improve now trims whitespace and verifies that the remaining passage fits within one editable character format run using the Windows Text Object Model. The adapter verifies it again when selecting and replacing the text. This updates the earlier blanket restriction on formatted paragraphs. The preview explains the copy fallback for unsafe formatting.
- Added a repeatable Windows PowerShell check for tabbed Notepad and WordPad. It creates a named sample and checks the exact text of all three paragraphs, focus, launcher count and native Undo. It targets only the named tab or WordPad sample for cleanup. Notepad exposes its hover popup under the editor window in UI Automation, so the probe also looks there for controls owned by TypeOn. It waits for confirmation before Undo. An immediate scripted Undo during read-back had correctly caused TypeOn to report an unconfirmed edit.

### Offline verification

- The root Release build completed with zero warnings and errors. All 338 Windows tests passed without skips. The native fixture verified exact RTF after Undo, styled whitespace, a leading emoji, repeated paragraphs, a changed style after analysis and protected text. It refused line breaks, links and embedded objects in the formatted replacement.
- The live checks passed in Windows 11 Notepad 11.2609.11.0 and WordPad with RichEdit 50W. Each editor confirmed seven edits. Hover corrected “was” to “were”, “teh” to “the” and “in order to” to “to”. Improve changed only the selected sentence, then the middle paragraph in a separate run. After a launcher Accept, Improve writing remained available on the refreshed review and corrected the remaining two issues. The first Undo kept the original correction and the second restored all three issues. All checks preserved the heading and following paragraph. WordPad retained the typeface, size, weight, italics and color and only offered Copy for a word spanning two styles. The tests closed the generated sample tab and RTF. No clipboard changes were needed.
- The native test editor passed seven inline, selection and paragraph edits with Undo. Both launcher and shortcut keyboard tests passed navigation, alternatives, Escape, replacement, focus and isolation of a second draft. The System theme test passed draft edits, resize, Undo, Redo, repeat launch, profile isolation, saving and cancellation. The tray check passed simulated taskbar recreation, reopening and Quit.
- All 48 default Rust tests passed offline. The separately enabled parity test matched 1,578 complete responses between the native checker and a local Release WebAssembly build.
- The root offline launcher reported a current build. The normal profile was relaunched and checked for a responsive process, visible launcher and independence from the command session's Windows job.

### Remaining verification

The live editor checks used disposable TypeOn profiles on this PC. WordPad covers the Windows RichEdit control. Microsoft Word, other rich text providers and other versions of Notepad need their own checks. The most recent live T3 Code results are in the preceding entry. This pass did not repeat the clipboard test there. Spoken feedback, other hardware, a real shell restart, prolonged tray outages and connected services remain unverified.

## Improve writing in Word and live composer verification on 14 December 2026

### Implementation

- The Word task pane now offers Improve writing on one selected passage or the paragraph at the caret. The local checker uses the body paragraph for grammar and casing, then keeps changes fully inside the selection. This action skips organization guide requests and inline annotations. The paragraph limit remains 4,096 UTF-16 units. A selection can include its final paragraph mark, which stays outside the edit.
- The preview highlights changed wording, offers the original text, and updates after an alternative, dismissal or restore. Apply rechecks the tracked selection against the current Word range, the full paragraph and the exact prefix and wording of each change. It sends up to 48 separate range edits from right to left. Overlapping fixes, stale selections, fields and affected content controls prevent the combined edit. Selection events during a write defer releasing the ranges until Word finishes confirming the change.
- Word now reuses a search for identical wording within the same paragraph. The regression uses two identical paragraphs after emoji. Correcting 24 alternating occurrences took two simulated host searches instead of 24. The text of every other occurrence stayed intact.

### Offline verification

- On installed Word 16.0 build 16.0.18014, the Release desktop focus monitor reported delegation to the add-in for both a caret and a selection with zero field reads. The probe created and closed its own unsaved sample. The regular tray process stayed running.
- The rebuilt Word pane and packaged Rust checker passed the simulated Word tests in Edge and Chrome with light, dark with reduced motion, and forced colors. The checks included preview focus, 240 px width at 200% text, dismissal and restore, cancellation, a stale selection, confirmation during a selection event, and exact edits to a selection and a paragraph. The local browser and Docs checks passed in the same runs.
- All 224 JavaScript tests passed with connections limited to loopback. The package checks passed 313 examples in each of two language modes on the Chromium, Firefox, Word and Docs checkers. The simulations covered read-only mode, duplicate clicks, adjacent and repeated text, malformed boundaries, changes outside a selection, incorrect document positions and tracked handle cleanup.
- The running Release app passed eight edits in the live T3 Code (Beta) composer. Four hover corrections, selected Improve, Proofread and Shorten, and paragraph Improve each produced the expected text and reversed with one Ctrl+Z. The launcher recovered with all suggestions. The test confirmed an empty composer and clipboard and submitted nothing.
- All 338 Windows tests passed. The source audit checked 125 labels, 89 handler references, headings, status announcements and theme contrast. The offline launcher reported a current build, with the regular process responsive and its launcher visible.

### Remaining verification

This pass built the Word package locally. It did not install the add-in or open a hosted Office.js session. Actual Word range behavior, formatting, Track Changes, annotation support and native Undo grouping still require a hosted test. Hosted Docs, connected accounts, screen reader speech, other devices, a real Explorer restart and prolonged shell outages remain open.

## WinUI 3 desktop work on 14 December 2026

The [Windows UI migration record](winui-migration.md) contains the initial pending inventory, dependency analysis, phased plan, interface changes, measured results and remaining verification.
