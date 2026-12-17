# TypeOn browser companion

The companion runs the same Rust checker as TypeOn for Windows. It checks the
focused paragraph on sites you enable. Text stays in the browser's extension
process and is neither saved nor sent to an online checker.

## Review from the keyboard

On new Firefox profiles, look for the blue **T** button beside the address bar.
You can also try **Alt+Shift+Y** to open TypeOn Companion for the current tab.
This opens site preferences. You still choose whether to enable checking.
If another extension uses the shortcut, use **Extensions → TypeOn Companion**.

Keep the caret in the editor. When the TypeOn badge appears, press Alt+Shift+R to
open review or to request a Gmail check. With the card open, hold Alt+Shift and
press Left or Right to navigate, O for another option, D to dismiss, U to
undo the last dismissal, A to restore all, C to copy, or Enter to accept
when available. Escape closes the card.
Each occurrence keeps your chosen wording while you navigate, dismiss and
restore suggestions in the current review. The card lists the available
shortcuts and announces the selected wording and option number. For a removal,
Accept deletes just the reviewed occurrence in a supported editor. If direct
deletion is unavailable, remove the text manually in the editor.

## Build and load

From the repository root, run `.\apps\browser\build.ps1`. It builds the Wasm
checker and creates `apps/browser/dist/chromium` and `apps/browser/dist/firefox`.

- In Chrome or Edge, open the browser's extensions page, enable Developer
  mode, and use **Load unpacked** with the `chromium` folder.
- In Firefox, open `about:debugging#/runtime/this-firefox`, select **Load
  Temporary Add-on**, and choose `dist/firefox/manifest.json`. Firefox removes
  the temporary add-on when the browser restarts.

## Verify Firefox on loopback

With Selenium installed and `FIREFOX_BINARY` and `GECKODRIVER` set to the local
executables, run `python apps/qa/verify-firefox.py` from the repository root.
The headless run loads the original package first. A temporary copy with
loopback access then opens the packaged popup in an extension frame. It checks
activation, corrections, recovery after losing the registered script and exclusion.

For a real permission test, run `python apps/qa/verify-firefox.py --toolbar`.
Use the temporary window and follow its instructions. Each manual step allows
15 minutes. Allow only 127.0.0.1.
Keep the sample sentence focused until the page requests exclusion. After
excluding the site, click the sentence again. The test checks a fresh page
load before showing **Passed**. If the test times out it shows **Test incomplete**.
The window closes after 20 seconds or when you choose **Close test**. Use
the process exit code and log for the final result. The editor trace records
focus, badge, highlight and click state without logging sentence contents.

## Enable a site

1. In TypeOn for Windows, add the browser executable to **Excluded apps**
   and save. Use `chrome.exe`, `msedge.exe`, or `firefox.exe`.
2. Open the companion from the browser toolbar. Confirm the desktop exclusion,
   choose **Enable this site**, and grant access to the current site.
   If Firefox closes the popup, reopen TypeOn. Choose **Finish enabling this site**
   if offered and check that the status says **Checking is enabled on this site**.
   A browser permission by itself does not enable checking on every port.
   If the checker is unavailable in the current tab, choose **Reconnect checker**
   and return focus to the editor. The popup checks for a response from the
   top-level page without reading the editor. A response confirms the script
   is present. Protected fields and unsupported editors still stay unchecked.
3. Use **Exclude this site** to stop capture immediately on the current
   origin. Other origins stay off until you enable them. If you return the
   browser to desktop checking, first clear the checkbox in the companion.

If the page, site exclusion or permissions change during setup, open the
companion again and review the current site. If preferences cannot load or
the browser takes longer than 15 seconds to answer a settings request, use
**Retry loading preferences**. After an unconfirmed save, check the displayed
state before continuing. A failed exclusion can leave checking enabled.

The browser's permission dialog can cover every port on the hostname. The
companion still checks only the exact enabled scheme, host, and port. The
desktop exclusion is configured separately from the companion.

Before reading an eligible field, the companion asks its background process
to verify the host permission and saved site preferences. This request contains
no editor text. If permission cannot be verified, checking stops. TypeOn
checks again before displaying a result, copying a suggestion or making an edit.

With the companion off, desktop checking in Chrome, Edge, and Firefox requires
a verified multiline writing field. TypeOn skips single-line and unverified
browser controls before reading their text.

Ordinary editable paragraphs and list items can show inline underlines,
including suggestions that cross common inline formatting. The badge opens a
review card with **Previous** and **Next** when the current line has several
suggestions. The companion checks only the focused line when an explicit line
break separates it from surrounding text. [Browser text highlights](https://developer.mozilla.org/en-US/docs/Web/API/CSS_Custom_Highlight_API)

In supported rich-text fields, spelling uses red underlines, grammar and
punctuation use blue, and clarity and related writing suggestions use purple.
In forced-colors mode the groups use wavy, double and dotted underlines,
respectively. The review card names the issue category and includes it in
screen-reader announcements. Dismissing a suggestion removes its underline.
Undo dismiss restores it.

**Accept** is available for eligible replacements within one text node through
the browser's native text edit command. Suggestions that cross formatting
boundaries, edit links, or lack an available native edit route use **Copy
suggestion**. Text inputs and textareas keep the badge and Copy action. The
companion rechecks focus, site permission, and the text range before either
action. Copy keeps the current review open. In ordinary fields, moving the
caret within the same unchanged line keeps your choices and dismissals.

If the editor declines the change or leaves the checked text unchanged,
TypeOn restores your selection and offers Copy or manual removal for that
review. A fresh check can offer Accept again in the same editor.

After you accept an edit in an ordinary rich text field, TypeOn checks the
line again. If the text, formatting runs and site settings still match the
expected change, the card remembers your choices for the remaining
suggestions. **Undo dismiss** restores them in reverse dismissal order, even
when an earlier correction moved the text. After two or more dismissals,
**Restore all** brings them back and shows the last one you dismissed.
If a dismissed replacement is no longer offered, you can review the new
suggestion. Typing, moving to another line or switching fields starts a
fresh review. Gmail and Slack
keep their separate draft rules. Live formatting and browser Undo checks
are pending. [Browser edit command](https://developer.mozilla.org/en-US/docs/Web/API/Document/execCommand)

Passwords, one-time codes, read-only and disabled fields, ignored elements,
and embedded frames are outside automatic review. The companion skips a rich
text block when it encounters protected, hidden, or unsupported markup.
Canvas editors still require a separate integration.

## Draft review in Gmail and Slack

| Host | How to open review | Available actions |
| --- | --- | --- |
| Gmail in English | Focus a supported compose body and choose **Check draft**. TypeOn reads the current line after that click. | Review, Accept for eligible text, and Copy. The route skips recipient and subject fields, signatures, quoted messages, and drafts with a recognized confidential-mode indicator. |
| Slack in the browser | Focus the message field on `app.slack.com` after enabling the site. | Review and Copy. The route skips search, sent-message editing, and recognized mention and emoji controls. |

Gmail shows **Checking draft…** while the checker is working. If it fails or
takes longer than 15 seconds, choose **Check draft** to try again. TypeOn
does not retry automatically or carry a result into a different draft.

This build uses host-provided page markers to recognize the compose fields. If
the markers are unavailable, TypeOn leaves the field unchecked. It checks the
draft identity again before presenting or copying a suggestion. Edits, focus
changes and in-page navigation clear the old review. Live coverage for Gmail
inline replies and pop-outs, confidential mode, and Slack channel, DM and
thread composers is pending. [Gmail compose](https://support.google.com/mail/answer/9259768?hl=en)
· [Gmail confidential mode](https://support.google.com/mail/answer/7674059?hl=en)
· [Slack message fields](https://slack.com/help/articles/201457107-Send-and-read-messages-in-Slack)

After building, run `node --test apps/browser/*.test.mjs` for the content script,
popup and packaged background checks.

[Chrome unpacked extensions](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world)
· [Edge extension sideloading](https://learn.microsoft.com/en-us/microsoft-edge/extensions/getting-started/extension-sideloading)
· [Firefox temporary add-ons](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/Your_first_WebExtension)

## Managed domain and redaction policy

Deploy the following matching values to the companion’s read-only managed storage through the browser’s enterprise policy. A personal site opt-in cannot override an organization exclusion.

```json
{
  "excludedDomains": ["private.example", "*.private.example"],
  "redact": ["Email", "Phone", "PaymentCard", "UsSsn"],
  "block": false
}
```

`private.example` matches only the named host. `*.private.example` matches descendants, including nested subdomains. The companion checks eligible top-level pages locally. It masks configured values before sending text to its own analysis worker, preserves UTF-16 positions, and ignores suggestions that overlap masks. Browser content goes to the packaged checker. The companion has no inference HTTP route.

Chrome and Edge use the bundled policy schema. Firefox loads its managed values from its enterprise policy at startup and requires a browser restart to activate changes. [Chrome managed storage](https://developer.chrome.com/docs/extensions/reference/manifest/storage) · [Firefox managed storage](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/API/storage/managed)
