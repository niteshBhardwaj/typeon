# TypeOn feature batch and consolidated test plan

December 4, 2026 IST. This batch extends the Windows feature-study plan. The December 6 x64 Release build and automated regression pass are recorded in the consolidated results. The live acceptance table remains open where the current build has no host evidence. [Consolidated results](../../evidence/typeon-feature-batch/results.md)

## Implemented in this batch

| Feature | Where to use it | Current scope |
| --- | --- | --- |
| Local drafts and templates | **Proofread → Save draft** or **Draft options** | Explicit save and reopen, Save a copy, version history, plain-text import and export, email, meeting notes, and article outline templates. The library is private to the Windows profile. The most recent 20 versions are retained. |
| Draft metrics and review isolation | **Proofread** | Word, character, and paragraph counts update as the draft changes. Replacing the draft context clears suggestions, online previews, and editor Undo history. |
| Shared drafts | **Proofread → Draft options** | An opted-in TypeOn account can explicitly publish a copy. The owner can grant and revoke view, comment, and edit access for accounts in the same configured group. Comments identify the saved text revision. Concurrent edits use revision checks and require refresh after a conflict. |
| Academic and career tools | **Writing tools → Rubric feedback** or **Cover letter** | Both tools show the selected provider before sending the two fields the user filled in. An eligible connected ChatGPT plan is preferred. If no eligible plan is connected, a TypeOn service account with passage access can run the tool. The response appears in a read-only preview with Copy response. |
| Google Docs review and Accept | **TypeOn → Review selected text** in a document with the bound sidebar installed | On-demand checking within one body paragraph or list item. A paired Chrome or Edge extension applies a verified correction with one native text input or Delete. It checks the resulting text and formatting. Manual paste, Go to text, Copy, and Dismiss are available. [Build and test setup](../../apps/google-docs/README.md) |
| Browser rich-text review | TypeOn Companion badge on enabled sites | Exact ranges across supported inline formatting, Previous and Next in the card, and native Accept within one eligible text node. Cross-format suggestions use Copy. Chrome, Edge, and Firefox host results are pending. [Companion setup](../../apps/browser/README.md) |
| Gmail and Slack draft review | **Check draft** in Gmail and the TypeOn badge in Slack’s active browser composer | Draft-body review and Copy. Gmail requires an explicit check and skips recognized signatures, quotes, and confidential-state markers. Slack limits capture to its recognized message composer and skips mention and emoji controls. [Compose routes](../../apps/browser/README.md#draft-review-in-gmail-and-slack) |
| Word Online review and corrections | **TypeOn Review → Review document** | Paragraph-numbered suggestions, section navigation, Go to text, Dismiss, and checked range replacement in Editing mode. Viewing mode offers review when the pane is available. [Word web setup](../../apps/word/README.md#word-for-the-web) |

Plain-text import accepts UTF-8 and BOM-marked UTF-16. Export uses UTF-8. An untouched draft keeps its original line breaks. After editing, TypeOn uses the first line-ending style from the source, defaulting to CRLF for a new draft. Shared drafts use local proofreading and are refreshed on request. The service enforces current membership and role on every shared request, and the client clears a revoked draft when it receives that response or the user changes account.

## Remaining feature work

| Area | Work still open |
| --- | --- |
| Additional editing hosts | Direct editing or additional compose fields in webmail and chat. Qualify the Word Online and Google Docs native edit and Undo paths in the live pass. |
| Word integration | Native inline annotations and native Read Mode remain unresolved. The review list and Viewing-mode paths already exist. |
| Hosted workflows and administration | Production Canvas handoff, external connector write integration, and managed administration beyond the implemented policies and reporting. Prepare isolated host or tenant access before implementing or qualifying their production paths. |
| Other platforms | macOS, iOS, Android, and Safari require separate platform work. |

Trusted Windows signing, signed-candidate qualification, and side-by-side product comparison are open release verification items. Outlook and enterprise sign-in remain outside the current test scope. [Feature-study milestones](10-feature-study-implementation.md) · [Release audit](../../evidence/TASK-50-release-audit.md)

## Automated regression pass

Run from the repository root on Windows.

```powershell
dotnet build .\apps\windows\TypeOn.slnx -c Release -p:Platform=x64
dotnet test .\apps\windows\WritingAssistant.Tests\WritingAssistant.Tests.csproj -c Release -r win-x64
cargo test --manifest-path .\engine\Cargo.toml --locked --workspace
node --test .\apps\browser\policy.test.mjs
Push-Location .\apps\word
node --test
Pop-Location
```

Use the focused regression cases below to track automated coverage.

- **Local library**. Verify first save, overwrite as new revision, unchanged save, save a copy, restart, and restoration. Exercise version 21, simultaneous saves from the same revision, a corrupt library entry, read and write failures, and empty drafts. Verify BOM decoding, malformed Unicode rejection, LF and CRLF, mixed line endings on untouched import, emoji, combining marks, and the size limit.
- **Sharing service**. Provision an owner, viewer, commenter, editor, and outsider in an isolated loopback instance. Use different keys and test every operation under each role, including directly calling the API. Reject a key used with another account ID. Verify that the outsider group gets neither list metadata nor document content when it knows the ID. Race edits based on the same revision, require exactly one commit, and check that concurrent comments and access changes preserve unrelated records. Revoke access and verify the next list, read, comment, save, and access call. Restart the service and verify the saved document and current access list.
- **Guided writing**. Use the isolated inference service to record the two intended inputs. Test denied passage access, policy change, redaction, timeout, cancel, retyping during a request, and account switch. Confirm the result cannot edit an editor. Use a rubric with one absent criterion and cover-letter facts with a deliberate gap in required experience so the test can detect fabricated evidence or qualifications.
- **Google Docs sidebar and extension**. Build with `./apps/google-docs/build.ps1 -Offline` and run `node --test ./apps/google-docs/accept.test.mjs ./apps/google-docs/native.test.mjs`. Check repeated text after emoji, formatting boundaries, links, single-style runs, stale selections and tabs, and clipboard denial. Inspect the one-edit dispatch, rejection of unpaired frames and replays, and post-edit verification of text and formatting.
- **Browser rich text**. Use the policy cases for cross-format offsets after emoji, safe native-edit ranges, protected and CSS-hidden descendants, and DOM replacements that retain identical wording. Check that only the focused line is read across explicit line breaks and that an excluded origin never reaches a text getter.
- **Gmail and Slack**. Run the compose policy cases for explicit Gmail review, protected siblings, confidential-state changes, and Slack mention and emoji boundaries. Reuse an editor with identical text under a different draft ID, route or thread identity. Check that the previous review cannot be copied and that a newer Gmail draft needs its own Check draft action.
- **Word Online**. Use the Word adapter cases for section navigation, character-cap continuation, tracked range release, exact repeated occurrences after emoji, isolation across documents, a switch to Viewing mode during an edit, and rejection of edits in Word fields and content controls. Inspect the generated web manifest for the configured HTTPS source.

## Windows acceptance pass

| Check | Procedure and expected result |
| --- | --- |
| Local draft lifecycle | Save a synthetic draft, reopen after TypeOn restarts, create and restore versions, and open two drafts with identical text. New, open, import, and explicit quit must offer Save, Discard, and Cancel when appropriate. No action on the new draft should apply the old draft’s correction or Undo history. |
| Text import and export | Round-trip a multiline UTF-8 document with emoji, combining marks, and an empty line. Export without editing and compare text exactly. Repeat with BOM-marked UTF-16, LF, CRLF, an oversized file, and a corrupted file. Verify that selecting Cancel keeps the current draft. |
| Templates and metrics | Use all three templates by keyboard and change the contents. Compare metrics on blank text, multiple paragraphs, contractions, and emoji. Confirm that the template never overwrites existing work without the save/discard choice. Record known word segmentation limits for writing without spaces. |
| Shared draft roles | Use two distinct Windows profiles against the same isolated service. Repeat as viewer, commenter, and editor. Confirm read-only mode, versioned comments, and that Save publishes only the explicit edit. Attempt a stale save, then refresh and confirm suggestions are recalculated against the updated text. Revoke access during an open draft and verify that the next refresh or server action clears it. Verify that switching accounts during a request never shows the prior account’s response. |
| Rubric feedback and cover letter | Use a connected ChatGPT plan without an API key, then repeat through a TypeOn writing service account. Check the labeled provider and exact fields sent. Record criteria covered, missing evidence, names, dates, quantities, responsibilities, and any unsupported claims. Exercise cancel, retry, account change, and copying the read-only output with keyboard and screen reader. |
| Existing desktop review | Test the Notepad badge, click-to-review, Explain this fix, the direct document shortcut, filters, Accept All, Dismiss All and Undo dismiss. Verify that Cancel or dismissing suggestions leaves the draft unchanged, and that one native Ctrl+Z restores an accepted edit. Reopen after TypeOn restarts and confirm that two tabs keep independent dismissal history. |
| Existing online correction | Use a connected ChatGPT plan with synthetic multiline text. Verify exact Copy, Accept only on the original selection, one native Ctrl+Z, and stale-result rejection after typing or switching drafts. Exercise Cancel and Retry. |
| TypeOn Chat with a ChatGPT plan | With an eligible plan connected and no TypeOn service account, send a synthetic writing question from **Chat** and verify a ChatGPT reply. Preview and explicitly attach a test passage, switch editor drafts, and verify that only the chosen passage is shared. Remove it, send a new question, and confirm the reply uses the new message. Cancel one request and sign out or switch the ChatGPT account during another. Verify that late replies stay hidden and the next window identifies the current service. |
| Word and browsers | In Word, repeat the 20-page list fallback and single Undo, then check source matching and terms on supported surfaces. In Chrome, Edge, and Firefox, exercise allowed drafts, OTP fields, excluded sites, and iframe transitions with the companion on and off. Require zero protected-field reads and recovery on allowed content. |
| Google Docs one-click Accept and native Undo | Install the bound sidebar and pair the extension in a disposable document in Chrome and Edge. Check a paragraph and a list item with repeated errors after emoji in plain, bold, italic, and colored runs. Click Accept once on the second error and verify the exact resulting text, formatting, list structure, and neighbors. Press Ctrl+Z once in Docs and compare the full original text and formatting. Repeat for Delete, a formatting boundary, a link, a read-only document, and the manual fallback with clipboard denied. Switch tabs, move the caret, edit during preparation, and double-click Accept. Verify stale and repeated edits are rejected and the direct route leaves the clipboard unchanged. |
| Browser rich text | In Chrome, Edge, and Firefox, check a disposable rich-text paragraph or list item containing bold, italic, linked and plain runs. Navigate repeated corrections, apply the eligible one, compare formatting and neighbors, and verify that one native Ctrl+Z restores the original. Confirm that the cross-format correction uses Copy, that edits and focus changes invalidate the card, and that composition and excluded or protected fields get no reads. Qualify webmail and chat compose fields independently before listing support. |
| Gmail draft review | Use synthetic unsent drafts in a test Gmail account. Check new compose, inline reply and pop-out separately. Record whether the draft body is recognized and whether Copy leaves the draft, recipients, signature and quote unchanged. Switch between two matching drafts. Enable confidential mode while a check is pending and measure protected reads and card cleanup. Leave all messages unsent. |
| Slack draft review | Use an isolated Slack workspace or designated synthetic thread. Test a channel, self-DM and thread composer separately, including identical unsent drafts and a switch where the editor is reused. Confirm mention, emoji, link and surrounding text stay intact, search and sent-message editing have zero reads, and Copy does not add or send a message. |
| Word Online document review and corrections | Upload the generated web manifest in an isolated browser document. Use a long document with errors in several sections and two identical errors after emoji in one formatted paragraph. Navigate forward and back, Go to the second occurrence, Accept it, and verify styles and neighboring text. Focus the document body and check one native Ctrl+Z. Repeat with Track Changes, Viewing mode, a content control, another document tab, and a second editor modifying the reviewed text. Verify list refresh, blocked stale edits, and the list-only presentation. Record browser, Office mode, document type, and exact before and after text. |
| Accessibility and performance | Use keyboard only, NVDA, and JAWS to navigate the editor, dialogs, and review actions. Check focus restoration, high contrast, text scaling, and monitors at 60 and 120 Hz where available. Use the existing TASK-24 workloads and compare loaded review-card latency and compositor pacing to their acceptance thresholds. |

## Release qualification and evidence

Freeze one candidate after implementation. Record the build identity, OS and host versions, test commands and counts, fixture, expected and observed behavior, and any skipped or blocked steps. Store the consolidated results under `evidence/typeon-feature-batch/`. Record only synthetic draft material and omit credentials. Retest affected paths after any fixes.

Run the existing altered-package, wrong-publisher, downgrade, update, and rollback checks on the development candidate. Repeat signed install, update, rollback, host smoke checks, and screen reader verification after trusted publisher signing is available. Record the observed result for each individual check before using it in release claims. [Windows test matrix](08-windows-test-matrix.md) · [Release testing](06-testing-and-release.md)
