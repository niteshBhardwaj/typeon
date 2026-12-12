# TypeOn Gmail Draft Corrections

## Intent analysis

TypeOn users can review a supported Gmail draft and copy a suggestion. Give them a one-click way to accept an eligible correction while keeping Gmail's formatting and Undo behavior. The first implementation was selected in [Q1](requirements-analysis-questions.md#q1-product-owner-first-implementation). The [browser review architecture](../../../../codekb/typeon/architecture.md) describes the existing explicit review flow.

## Functional requirements

| ID | Requirement | Acceptance criteria |
| --- | --- | --- |
| FR1 | Offer **Accept** for a replacement that fits one eligible text run in an explicitly reviewed Gmail draft. | Given a supported, unchanged unsent draft with repeated wording, including text after an emoji, when the writer selects an eligible suggestion and clicks **Accept** once, then exactly that occurrence is replaced. Neighboring wording, formatting, selection of the draft, and compose metadata are preserved. |
| FR2 | Revalidate the active draft and suggestion immediately before the action. | Given a draft switch, caret or text change, policy change, or a recognized confidential marker that invalidates the review, when the writer attempts **Accept**, then no replacement is dispatched. If no safe edit is available in an otherwise eligible review, the current **Copy** action remains available for copyable suggestions. |
| FR3 | Preserve the browser's native edit history. | Given one successful **Accept** in a disposable Gmail draft, when the writer presses Ctrl+Z once with the body focused, then the original text and formatting return. |

## Non-functional requirements

| ID | Requirement | Acceptance criteria |
| --- | --- | --- |
| NFR1 | Preserve the existing Gmail read and permission boundaries. | Opening or focusing a draft still requires explicit **Check draft** before TypeOn analyzes text. The accept path adds no site permissions or analysis request of its own. Protected fields, recognized confidential drafts, signatures, quoted content, and unrelated compose fields remain outside the authorized edit context. |
| NFR2 | Preserve other review paths. | Existing generic browser Accept and Slack review and Copy regression cases pass without changes to those behaviors. |

## Constraints

- Work within the opt-in TypeOn browser companion and its existing Gmail compose recognition. The initial live check uses an English Gmail unsent draft in a Chromium browser.
- Use synthetic text for testing. The extension action operates on the draft body and does not send a message.
- Verify eligible and rejected ranges in automated tests, including exact occurrence, cross-format boundaries, and stale draft identity. A live check records browser, compose variant, expected and observed changes, and Ctrl+Z behavior.

## Assumptions

- An authorized disposable draft can be used for the live Gmail check. Automated tests can run independently of that access.

## Out of scope

- Additional Gmail compose recognition, new Slack edits, deletion-only corrections, and cross-format native edits.
- Word, Google Docs, and Windows desktop changes, and public extension distribution.

## Open questions

- Which supported Gmail compose variants pass the live edit and Undo checks? Record observed coverage before advertising support for each variant.
