# Gmail Draft Accept Implementation

| File | Change |
| --- | --- |
| `apps/browser/policy.js` | Gmail uses the existing single-run native replacement checks. Protected markup, links, and cross-format suggestions stay outside native edits. |
| `apps/browser/content.js` | The explicit review snapshot follows the edit through the final range check and safe selection restoration. A failed native command leaves Copy usable. |
| `apps/browser/policy.test.mjs` | Five regression cases cover exact range and single dispatch, scope changes, protected drafts, and fallback behavior. |

The browser bundle built offline for Chromium and Firefox. The focused Node suite passed all 21 tests, up from 16 at baseline. An isolated Chrome 158 run of the edited scripts against a synthetic Gmail-shaped draft confirmed the second occurrence was edited, one Ctrl+Z restored the original markup, a confidential-mode change blocked the edit, and Copy remained available after a rejected native command.

Live Gmail acceptance is pending. The available browser session has no authorized disposable Gmail test profile. Other compose variants still need live verification. There were no plan deviations.
