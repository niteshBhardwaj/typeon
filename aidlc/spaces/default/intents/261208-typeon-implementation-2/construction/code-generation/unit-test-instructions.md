# Browser Correction Test Instructions

## Setup and command

Use the installed Node runtime and existing `node:test` runner from the workspace root. The policy suite also loads the packaged Wasm checker. Build the companion before testing source changes.

```powershell
.\apps\browser\build.ps1 -Offline
node --test apps/browser/policy.test.mjs
```

## Coverage targets

| Requirement | Focused verification |
| --- | --- |
| FR1 | Map a repeated correction after emoji to its exact text node and verify one native insertion command targets that range. |
| FR2 | Verify protected markup and cross-format ranges reject native editing. Simulate a stale or confidential draft before the edit and check that no command is issued. |
| FR3 | Verify the content script dispatches one native command without editing a text node directly. A live Gmail test checks native Ctrl+Z and formatting. |
| NFR1 | Verify explicit review precedes Gmail reads and that accepting a suggestion issues no additional checker request. |
| NFR2 | Run the existing generic rich-text and Slack tests for eligible Accept and Slack's Copy-only behavior. |

Use synthetic DOM nodes, selections, storage, and checker responses in the existing test file. Keep the command mock accountable for its selection, text, and call count. Keep the existing browser suite green. The selected testing strategy sets no numeric line-coverage floor.

## Live acceptance

In an authorized disposable English-language Gmail draft in Chromium, review a line with a repeated correction after emoji. Accept the second occurrence, check the surrounding markup and draft metadata, and press Ctrl+Z once in the body. Record whether the result restores the original text and formatting. Keep the draft unsent.
