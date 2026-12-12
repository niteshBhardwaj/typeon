# Build and Test Summary

The test set includes the TypeOn Windows suite, native Rust checker tests, Node browser and add-in suites, and an isolated Chromium check of native editing against a synthetic Gmail-shaped draft. No numeric coverage threshold applies to this change.

## Target Verification Matrix

| Target ID | Source | Expected | Actual | Evidence | Owning Stage | Verdict |
| --- | --- | --- | --- | --- | --- | --- |
| FR1 | Requirements analysis | Apply the selected occurrence in one eligible run | Only the second occurrence in a bold run changed. The neighboring text, signature, quote, and subject were preserved. | Chrome 158 synthetic draft and Node focused suite | Build and Test | Met |
| FR2 | Requirements analysis | Stale or protected drafts receive no native edit | A recognized confidential-mode change prevented the edit. Node also checked stale draft identity and Copy after a rejected command. | Chrome 158 synthetic draft and Node focused suite | Build and Test | Met |
| FR3 | Requirements analysis | One Ctrl+Z in a disposable Gmail draft restores the original text and formatting | One Ctrl+Z restored the original markup in a synthetic draft. A signed-in Gmail test profile was unavailable. | Chrome 158 synthetic draft | Build and Test | Unverified |
| NFR1 | Requirements analysis | Explicit review and existing read and permission boundaries | The headless browser ran one review before Accept. The tests confirm zero protected reads and the manifest has no permission changes. | Chrome 158 synthetic draft, Node focused suite, and source diff | Build and Test | Met |
| NFR2 | Requirements analysis | Generic and Slack behavior remains compatible | Browser policy and content-script regressions passed. | Node focused suite | Build and Test | Met |

Both browser bundles and the Windows Release build succeeded. All automated regression suites passed. Live Gmail acceptance is open, and public distribution is outside this change.
