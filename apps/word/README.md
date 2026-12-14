# TypeOn for Word

The Word task pane owns review in Word. The Windows assistant skips Word before requesting text or drawing an overlay. Open the pane and choose **Review at cursor** to start a session in that document window.

## Improve a selection or paragraph

Select a passage within one body paragraph, or place the cursor in the paragraph, then choose **Improve writing**. The local checker uses the paragraph for context and keeps only changes fully inside the selection. The paragraph limit is 4,096 UTF-16 units. Improve skips guide requests and inline annotations. Loading the add-in itself still requires the Office host and Office.js.

Expand **Original text** to compare wording. Choose a different replacement or dismiss a suggestion to update the preview. **Cancel** leaves Word unchanged. **Apply changes** writes the verified ranges individually, from right to left. Word controls how many native Undo steps these edits require. The paragraph mark stays untouched.

Previewing another selection requires a fresh **Improve writing** action. Moved selections, changed text, overlapping fixes and unverified targets prevent the edit. The combined preview accepts up to 48 changes. For a larger set, dismiss individual changes or use **Review at cursor**. Fields and content controls require manual editing. In Word Online, viewing mode permits preview only.

## Review individual corrections

Choose a replacement from the list to preview the full wording. **Undo dismiss** restores a card and its selected wording. **Undo group dismissal** brings back a consistency group. You can undo dismissals one at a time, most recent first. After two or more dismissals, **Restore all** brings both cards and groups back together. A fresh review clears this history. Accepting an edit requires another review before making a second edit.

Review covers the body paragraph at the cursor and up to two on either side. Paragraphs longer than 4,096 UTF-16 units are skipped and reported in the pane. The checker runs in a WebAssembly worker in the pane. If the worker stops responding for 15 seconds, the check ends. Start a new review to try again. **Go to text** selects the checked occurrence. **Accept** uses one Word range replacement and preserves the document’s Track Changes setting. Focus the Word document body to use native **Ctrl+Z**.

The pane automatically selects a proofreading language per passage. See the [language coverage table](../../evidence/TASK-23-language-coverage.md) for the available checks and their evaluation.

Choose **Review document** to compare date formats, quotation marks and the spelling of *email* across the document body. Review covers up to the first 40 paragraphs and 32,768 UTF-16 units and reports any limit or skipped paragraph. The most common convention wins. A tie uses the first convention found. Expand a group to preview every replacement. **Accept in reviewed text** rechecks the captured paragraphs before submitting the changes together. The selected convention applies only to the reviewed text.

The English consistency groups are hidden when a reviewed passage is identified as another supported language.

The list requires WordApi 1.4. Inline marks require WordApi 1.7 and Word’s connected Microsoft 365 annotation service. The same checked list actions remain available when marks cannot be inserted. The add-in uses annotations as visual markers and applies corrections through the pane. [Microsoft’s Word annotation requirements](https://learn.microsoft.com/en-us/office/dev/add-ins/word/annotations)

## Word for the web

Open the TypeOn pane and choose **Review document**. The list shows each correction’s body paragraph number. **Next section** and **Previous section** move through the document in sections of up to 40 paragraphs and 32,768 UTF-16 units. **Refresh section** checks the same section again. Spelling, grammar, punctuation, and other local suggestions use the same checker as the desktop pane. Consistency groups compare conventions within the reviewed section.

Choose **Go to text** to select the exact occurrence. In Editing mode, **Accept** verifies the paragraph and the selected occurrence before using Word’s range replacement, with Word’s existing Track Changes setting. Viewing mode keeps the review list available when Word allows the pane to open. Word fields and content controls use manual editing. When Word reports a document change, the pane clears the old list and offers a fresh review. Native Undo and formatting behavior in the browser are part of the live test pass. [Word API availability](https://learn.microsoft.com/javascript/api/requirement-sets/word/word-api-requirement-sets) · [Word coauthoring events](https://learn.microsoft.com/en-us/office/dev/add-ins/word/word-add-ins-events)

For the web test, build the pane and start the same local HTTPS server described below. In an isolated Word document in the browser, open **Home → Add-ins → More Settings → Upload My Add-in** and choose `apps/word/dist/manifest.web.xml`. The generated manifest defaults to `https://localhost:43111`. If the test pane is served from another trusted HTTPS origin, pass that origin with `-WebOrigin` when building. [Microsoft’s Word web sideload instructions](https://learn.microsoft.com/en-us/office/dev/add-ins/testing/sideload-office-add-ins-for-testing)

## Organization style guide

Set `TYPEON_WORD_GUIDE_ORIGIN` to the preference service’s HTTPS origin or a local loopback service in development. With the guide configured, open **Organization style guide**, enter your provisioned account details, and choose **Use guide**. The next Word review fetches the current version for your group. Organization terms appear in the suggestion list with their explanations. English paragraphs can also show brand-tone feedback. **Disconnect guide** returns the pane to local checking. The Word service retrieves only the guide. Document text stays with Word’s local checker. [Publishing and access setup](../../services/preferences-sync/README.md#organization-style-guides-and-brand-tones)

## Source matches and citations

Open **Source matches and citations** and choose **Scan document**. Word downloads the configured source library. The task pane compares paragraphs locally without sending the draft to the server. It aligns passages of at least eight consecutive words or numbers within a single paragraph, allowing differences in case, punctuation, and spacing. Each result shows the paragraph number, original excerpts, and the source’s rights and link when available.

The scan covers the first 40 body paragraphs and up to 32,768 UTF-16 units. It reports skipped oversized paragraphs and match limits. **Cancel scan** clears the in-flight scan and prevents late results from appearing. A zero-match result applies only to the named library and the scanned text.

Choose **APA 7**, **MLA 9**, or **Chicago 18**, then a reference, in-text citation, or Chicago note. **Copy citation** copies text and available rich formatting for pasting at the chosen location. If clipboard writing is unavailable, the pane selects the citation for **Ctrl+C**. Check the citation for any page or paragraph locator your quotation needs. The pane flags missing authors and dates and formats the available metadata.

Install the citation formatter with `npm ci --prefix services/source-matches --ignore-scripts` and set `TYPEON_SOURCE_CORPUS` to an authorized corpus before starting the Word server. Use [the synthetic corpus](../../fixtures/source-matches/authorized-corpus.json) for local QA. The same-origin HTTPS library route distributes the entire configured corpus to the add-in, so configure only material you can share with users of that server. [Corpus format and citation credits](../../services/source-matches/README.md)

## Knowledge Share

Set `TYPEON_WORD_KNOWLEDGE_ORIGIN` to the authenticated preferences service origin. For local development, the HTTP loopback origin is supported. The Word pane proxies only the current account’s catalog read. [Provision and publish a glossary](../../services/preferences-sync/README.md#knowledge-share)

In **Knowledge Share**, sign in with the assigned TypeOn account and choose **Connect and find terms**. Choose a term with the mouse or keyboard to read its definition, list, and any published reference or contact. TypeOn matches names and aliases locally across up to 40 body paragraphs and shows when it checked the catalog. It refreshes access while the definitions are open and removes cards when the catalog changes or becomes unavailable. The scan leaves the document unchanged and sends no document text.

On Word desktop build 16.0.20625.20142, choose **Viewing** from the mode menu beside **Share** to use the Knowledge Share pane while the document is read-only. Word’s native **Read Mode**, opened from the status bar or **View** tab, hides the pane on this build. To look up a term while staying in that layout, enter the term in **Company terms** in the TypeOn Windows app. [Word document modes](https://support.microsoft.com/en-us/word/document-modes-in-word) · [Word Read Mode](https://support.microsoft.com/en-us/word/read-documents-in-word)

## AI-text estimate preview

Open **AI-text estimate**, enter your provisioned TypeOn account details, and choose **Estimate**. Word verifies access before reading the document. The local Word service checks English prose and describes the strength of the signals and how many words and body paragraphs it assessed. **Uncertain** indicates intermediate scores. **Mixed signals** indicates both stronger and weaker signals. **No estimate** indicates that every passage was skipped. False positives and missed generated text are possible. Use the preview to review your own drafts. Authorship requires independent evidence.

The preview covers the first 40 body paragraphs and up to 32,768 UTF-16 units. It skips paragraphs over 4,096 UTF-16 units or under 100 words. It also skips passages where English cannot be confirmed or the model's tokenizer exceeds its input limit. It sends the captured text to the Word service on this computer. The local service keeps the estimate and text in memory for the duration of the request. [Enable the preview and configure access](../../services/ai-text/README.md)

## Authorship

In **Authorship**, choose **Start tracking** for the current document. **Pause** opens an unknown interval until you resume. **Stop** keeps the history available and lets you delete it. Save the Word document to persist or remove its history. Reopening the pane requires a new opt-in.

Authorship requires WordApi 1.6. It saves up to 200 event records in the document's add-in settings. Word reports local or remote paragraph changes. Those events have unknown origin and can also follow verified TypeOn edits. A verified TypeOn edit records its operation ID and paragraph-relative UTF-16 span. The history omits draft text and clipboard contents. [Word paragraph events](https://learn.microsoft.com/en-us/office/dev/add-ins/word/word-add-ins-events) · [Office document settings](https://learn.microsoft.com/en-us/javascript/api/office/office.settings)

Pasting into the document uses Word's ordinary clipboard command. TypeOn records the resulting paragraph change as **origin unknown**. The add-in's local server explicitly disables clipboard reading for the pane. Clipboard access and the identity of the most recent copying app cannot verify who wrote the copied text. [Word event source](https://learn.microsoft.com/en-us/javascript/api/word/word.eventsource) · [Windows clipboard owner](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getclipboardowner)

### Reports and Canvas

Open **Authorship report**, choose a history scope and whether to include event replay, then choose **Preview report**. The recipient sees those event counts and, with replay enabled, recorded event types and times. Replay shows unknown intervals, including pauses, and flags earlier events outside the scope. Reports omit document text, file information, paragraph and operation IDs, and clipboard data.

Share the preview with one provisioned TypeOn account and choose an expiry. The link asks for that account's access key. The author can open or revoke the link from **Manage links**. Revocation removes the report from the service and clears an open recipient view on its next check.

With a Canvas destination configured, the pane shows the assignment URL and the recipient account alongside the report link. Copy the report link, open the assignment, and submit it as **Website URL**. The person grading needs the TypeOn account named in the share. Canvas receives the report URL and its unauthenticated sign-in page. Use a deployed report origin reachable by the recipient for a real assignment. [Canvas Website URL submission](https://community.instructure.com/en/instructure/kb/articles/661212-how-do-i-enter-a-url-as-an-assignment-submission)

The Word server uses Node.js 24 for sharing. Set `TYPEON_REPORT_DATABASE` to a writable SQLite path and set `AccountKeys__<id>` for each account to the SHA-256 hex digest of its provisioned access key. Use a distinct random key of at least 32 bytes encoded as base64url for each account. For development the report origin is `https://localhost:43111`. For deployment, place the Word assets and report API behind the same HTTPS origin, set `TYPEON_REPORT_ORIGIN` to that origin, and point the Word manifest to it. To offer a Canvas handoff, set `TYPEON_CANVAS_ASSIGNMENT` to the institution's HTTPS `courses/<course>/assignments/<assignment>` page. The report service works with sharing alone when the Canvas setting is absent. Without a database setting, the pane still offers local preview.

## Sensitivity policy

On a host where Word checking requires a sensitivity label, set `TYPEON_WORD_SENSITIVITY_POLICY` to a JSON file with `allowed` and `restricted` lists of `siteId` and `id` GUID pairs. The label and tenant IDs must both match. An absent, unrecognized or unreadable label denies access. The [synthetic policy](../../fixtures/word-sensitivity/task-43.json) is for local tests.

The policy-enabled pane requires a verified label reader and change notification bound to its own document. Until that provider is available, the pane turns off review and the host refuses estimate requests and new report publishing. The Office.js sensitivity-label API for Word is currently a preview. The Windows probe can inspect label availability through the native Office object model using a blank Word document. [Word and Office.js sensitivity labels](https://learn.microsoft.com/en-us/office/dev/add-ins/develop/sensitivity-label) · [Native label read](https://learn.microsoft.com/en-us/office/vba/api/office.sensitivitylabel.getlabel) · [Native label event](https://learn.microsoft.com/en-us/office/vba/api/office.sensitivitylabel.labelchanged)

```powershell
node --test .\apps\word\sensitivity.test.mjs
.\apps\windows\qa\Probe-WordSensitivity.ps1
```

## Local development on Windows

From the repository root, build the pane with the existing Rust toolchain and run its tests.

```powershell
rustup target add wasm32-unknown-unknown
.\apps\word\build.ps1
node --test .\apps\word\authorship.test.mjs .\apps\word\review.test.mjs .\services\authorship-reports\report.test.mjs
npm ci --prefix services/source-matches --ignore-scripts
node --test .\apps\word\source-matches.test.mjs .\services\source-matches\source-library.test.mjs
```

Use Microsoft’s Office add-in development certificate and run the local server. Run the sideload command from a second PowerShell window. It opens a Word development document with the pane already attached. [Microsoft’s Word add-in tutorial](https://learn.microsoft.com/en-us/office/dev/add-ins/tutorials/word-tutorial)

```powershell
npx --yes --package office-addin-dev-certs office-addin-dev-certs install --days 1
$typeOnCertDir = Join-Path $env:USERPROFILE '.office-addin-dev-certs'
$env:TYPEON_SOURCE_CORPUS = (Resolve-Path '.\fixtures\source-matches\authorized-corpus.json').Path
node .\apps\word\serve.mjs (Join-Path $typeOnCertDir 'localhost.crt') (Join-Path $typeOnCertDir 'localhost.key')
```

```powershell
npx --yes --package office-addin-dev-settings office-addin-dev-settings sideload .\apps\word\manifest.xml desktop --app Word
```
