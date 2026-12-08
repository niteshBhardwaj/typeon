# 4. Build the writing features in dependency order

[Build plan](README.md) · Previous: [Host integrations](03-host-integrations.md) · Next: [Document, team, and agent features](05-documents-teams-and-agents.md)

**Entry criterion.** Begin this phase after the Windows badge, review card, and Rust DLL complete a correction in a real external editor. Repeat each acceptance test in the Windows hosts assigned in the [test matrix](08-windows-test-matrix.md).

## 1. Ship everyday proofreading

1. Start with an appropriately licensed lexicon and frequency data for one English dialect. Implement spell checking with ranked candidates, repeated words, and high-confidence punctuation, spacing, casing and agreement rules. Add contractions, quoted text, identifiers, URLs, email addresses and proper names to the evaluation corpus. Keep the one-sentence demo rule out of the production rule pack.
2. Add categories for correctness, clarity/conciseness, vocabulary/engagement, and delivery. Create category labels, accessible icons and an explanation template for each rule. Add word-choice, fluency, inclusive wording, and sentence-level alternatives as the corresponding rules or models meet evaluation thresholds.
3. Build review-all. Show category, original text, proposed change and reason. Choose an issue to bring it into view where navigation is supported. Include **Accept**, **Dismiss**, **Learn more**, and **Add to dictionary** for spelling cases. A draggable screen-edge tab can open the same list as the badge. Remember its position per display/app and restore it after review.
4. Resolve overlapping suggestions deterministically. After an acceptance, recheck the paragraph and update the count. Preserve a dismissal through scrolling and unrelated edits while the original occurrence remains identifiable. Discard it when that occurrence changes.
5. Add sentence-level rewriting with a before/after preview. Confirm the original sentence is still current before a single undoable edit. Test multiple changes inside one sentence as one undo action.

**Exit test.** In an email draft with a misspelling, wordy phrase and alternative word, the writer can identify each type without relying on color, accept one, dismiss one, and add a name to their dictionary. In a long document the list names the portion reviewed and loads more as the writer moves. [Grammarly desktop guide](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Personal dictionary](https://support.grammarly.com/hc/en-us/articles/115000091491-How-do-I-use-my-personal-dictionary)

## 2. Add settings, languages and local persistence

- **Settings UI.** Put settings in the Windows tray as well as the card. Add keyboard shortcuts, suggestion-category toggles, tone on/off, account, updates, pause for one hour, and per-app/site exclusions. Document local-only controls versus those synced to the account. Use OS accessibility labels and expose visible focus order.
- **Personal dictionary and dialects.** Add, list and delete custom words. Apply changes immediately by invalidating the affected cache. Start with US and UK English, then add Canadian, Australian and Indian English for the five desktop reference dialects. Cover punctuation, grammar and vocabulary as well as spelling.
- **Multilingual proofreading.** Detect language per passage, allow a user override, and support mixed-language documents. Introduce a published language × capability matrix for spelling, grammar, clarity, rewriting and translation. Each language needs evaluation by fluent reviewers. Grammarly documents different coverage for multilingual correctness and more advanced suggestions.
- **Account sync.** Use a local store for preferences and dictionary entries. Sync changes with versioned updates and deletion records so one device cannot resurrect a removed word. Store session secrets in platform credential stores. Verify logout, offline changes, reconnect and an account switch.
- **Privacy rules.** Keep exclusions locally enforceable before network or analysis starts. Track a monotonic expiry for an active pause and a persisted expiry for restart. Clear cached context and cancel pending checks when a writer pauses, signs out or blocks the current app/site.

**Exit test.** Set UK English, add a surname and turn off a suggestion category. Confirm consistent results in two editors, restart, then sync to a second Windows device. A disabled app produces no analysis request. [Desktop preferences and dialects](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Multilingual suggestions](https://support.grammarly.com/hc/en-us/articles/39345737251469-Introducing-Multilingual-Suggestions) · [App and site exclusions](https://support.grammarly.com/hc/en-us/articles/4406998780813-How-to-choose-where-Grammarly-for-Windows-and-Mac-works)

### Reference coverage for language testing

Use four separate release checks. The reference product documents five English dialects, a beta with correctness suggestions in 24 additional languages, paragraph rewrites in six languages beyond English, and 19 selectable language or regional options for translation. The 19 include regional variants. For example, build a Japanese finished-sentence clarity test in Windows Word and an eligible text control, a French paragraph-rewrite test, and a translation test that distinguishes Brazilian Portuguese from the other Portuguese option. Chinese appears in the correctness list and is absent from the published list for finished-sentence clarity. Capture both a positive and an unsupported case per operation, and publish the languages that pass your own evaluation. [Desktop dialects](https://support.grammarly.com/hc/en-us/articles/4412816078349-Grammarly-for-Windows-and-Grammarly-for-Mac-user-guide) · [Multilingual suggestions](https://support.grammarly.com/hc/en-us/articles/39345737251469-Introducing-Multilingual-Suggestions) · [Paragraph rewrites](https://support.grammarly.com/hc/en-us/articles/30916398193037-Introducing-paragraph-level-rewrites) · [Translation options](https://support.grammarly.com/hc/en-us/articles/27518589299725-Introducing-Grammarly-s-translation-feature)

## 3. Tone, delivery and strategic feedback

1. Train, license or integrate a tone classifier. Calibrate labels on human-rated messages and allow multiple tones with confidence thresholds. Show a compact tone indicator on the badge or tab; open it for an explanation. Suppress low-confidence labels on short or ambiguous samples.
2. Add tone-adjustment alternatives, such as a more diplomatic sentence. Preserve intent and show a diff. Add impact feedback for unclear requests, buried deadlines, and missing information. Offer a follow-up question instead of inventing a recipient, date or fact.
3. Make feedback configurable per dialect, language and account. Use opt-in feedback on suggestion quality and synthetic examples for regression tests.

**Exit test.** Use an ambiguous sentence, a clear request, and a blunt email. Verify the first can produce no label, the second avoids a spurious impact suggestion, and the third offers a reversible tone edit that preserves the deadline. [Tone suggestions](https://support.grammarly.com/hc/en-us/articles/10674801783309-How-do-Grammarly-s-tone-suggestions-work) · [Strategic suggestions](https://support.grammarly.com/hc/en-us/articles/25351804320397-Introducing-strategic-suggestions)

## 4. Add an asynchronous model service

Give the clients one request format with operation type, allowed passage, locale, user instruction, cancellation ID and revision. Route via your service to a provider or your own inference server. Keep model credentials out of installers. Show when a feature sends text; keep remote operations disabled for excluded targets. Pass the smallest context needed and publish retention and deletion behavior.

Implement deadlines, cancellation, retry of safe reads, idempotent job submission, and bounded queues. Check responses against a schema. Model text is a proposed result; only the host adapter may change a document. A stream updates the preview. **Insert** becomes available when the final text is valid. If the editor changed, keep **Copy** available and ask the writer to select the intended passage again. If the network fails, keep local proofreading running.

## 5. Selected-text rewrites and translation

- Select a sentence or paragraph. Open the margin affordance or use **Rewrite selection** from the badge. Implement improve, rephrase, shorten, formal, friendly and custom instruction. Preserve names, numbers, protected terms, list structure and source language unless translation was requested.
- Show a preview with **Accept**, **Retry**, **Copy**, and **Cancel**. Apply in one checked edit. In rich text, preserve supported runs or explain that only a plain-text copy is available.
- Add source-language detection, an override and target language/region picker. Split long inputs at paragraph boundaries; detect failures per chunk and show coverage. Keep glossary terms consistent. Review all chunks before applying a multi-paragraph rewrite. If a host cannot commit the whole change safely, let the writer accept a paragraph at a time.
- Add personal voice profiles after ordinary rewrites pass quality review. Collect user-selected examples, expose editable traits for documents and messages, and allow deletion. Evaluate whether names, facts, and meaning survive voice changes.

**Exit test.** Translate or shorten a selection containing a date, price, product name and a link. The user sees the right target, can compare and cancel, and an accepted edit has the promised Undo behavior. [Paragraph rewrites](https://support.grammarly.com/hc/en-us/articles/30916398193037-Introducing-paragraph-level-rewrites) · [Translation](https://support.grammarly.com/hc/en-us/articles/27518589299725-Introducing-Grammarly-s-translation-feature) · [Voice profiles](https://support.grammarly.com/hc/en-us/articles/23153676821773-View-and-customize-your-voice-profile)

## 6. Drafting, replies, chat and context

1. Add a compose button to the badge and a keyboard-accessible right-edge tab. Support drafting a new passage, brainstorming, outlines, suggested replies, revisions, summaries and explanations. Reuse the same preview, insertion, retry and copy actions.
2. For chat, show the selection or active window by name and let the writer remove context, start a new chat or clear history. Confirm whether the alternate-window picker is present in the Windows reference build and tier. If you choose to provide it, verify the user-selected window before sending and keep it stable when foreground focus changes. Track this distinction under [A09](07-feature-inventory.md#a09).
3. Separate a free-standing answer from an edit. A summary stays in chat until the writer chooses **Copy** or **Insert**. Inserting into an empty field and replacing a prior selection use different actions and revalidation rules.
4. Deliver settings and enterprise permissions for context awareness, remote inference, and chat. Publish actual context and plan coverage. Grammarly’s own AI Chat guide describes account and app-specific availability. [Desktop AI Chat](https://support.grammarly.com/hc/en-us/articles/32955241736973-AI-Chat-in-Grammarly-for-Windows-and-Mac-user-guide) · [Generative assistance](https://support.grammarly.com/hc/en-us/articles/14528857014285-Introducing-generative-AI-assistance)

**Exit test.** Draft an email in a blank compose window, shorten a selected sentence, summarize a different explicitly attached document, then cancel a generation and switch windows. No canceled or stale response may insert itself. Record local typing latency during the entire sequence.
