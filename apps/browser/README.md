# TypeOn browser companion

The companion runs the same Rust checker as TypeOn for Windows. It checks the
focused paragraph on sites you enable. Text stays in the browser's extension
process and is neither saved nor sent to an online checker.

## Build and load

From the repository root, run `.\apps\browser\build.ps1`. It builds the Wasm
checker and creates `apps/browser/dist/chromium` and `apps/browser/dist/firefox`.

- In Chrome or Edge, open the browser's extensions page, enable Developer
  mode, and use **Load unpacked** with the `chromium` folder.
- In Firefox, open `about:debugging#/runtime/this-firefox`, select **Load
  Temporary Add-on**, and choose `dist/firefox/manifest.json`. Firefox removes
  the temporary add-on when the browser restarts.

## Enable a site

1. In TypeOn for Windows, add the browser executable to **Excluded apps**
   and save. Use `chrome.exe`, `msedge.exe`, or `firefox.exe`.
2. Open the companion from the browser toolbar. Confirm the desktop exclusion,
   choose **Enable this site**, and grant access to the current site.
3. Use **Exclude this site** to stop capture immediately on the current
   origin. Other origins stay off until you enable them. If you return the
   browser to desktop checking, first clear the checkbox in the companion.

The browser's permission dialog can cover every port on the hostname. The
companion still checks only the exact enabled scheme, host, and port. The
desktop exclusion is configured separately from the companion.

With the companion off, desktop checking in Chrome, Edge, and Firefox requires
a verified multiline writing field. TypeOn skips single-line and unverified
browser controls before reading their text.

Ordinary editable paragraphs and list items can show inline underlines,
including suggestions that cross common inline formatting. The badge opens a
review card with **Previous** and **Next** when the current line has several
suggestions. The companion checks only the focused line when an explicit line
break separates it from surrounding text. [Browser text highlights](https://developer.mozilla.org/en-US/docs/Web/API/CSS_Custom_Highlight_API)

**Accept** is available for eligible replacements within one text node through
the browser's native text edit command. Suggestions that cross formatting
boundaries, edit links, or lack an available native edit route use **Copy
suggestion**. Text inputs and textareas keep the badge and Copy action. The
companion rechecks focus, site permission, and the text range before either
action. Live formatting and Undo checks are pending. [Browser edit command](https://developer.mozilla.org/en-US/docs/Web/API/Document/execCommand)

Passwords, one-time codes, read-only and disabled fields, ignored elements,
and embedded frames are outside automatic review. The companion skips a rich
text block when it encounters protected, hidden, or unsupported markup.
Canvas editors still require a separate integration.

## Draft review in Gmail and Slack

| Host | How to open review | Available actions |
| --- | --- | --- |
| Gmail in English | Focus a supported compose body and choose **Check draft**. TypeOn reads the current line after that click. | Review and Copy. The route skips recipient and subject fields, signatures, quoted messages, and drafts with a recognized confidential-mode indicator. |
| Slack in the browser | Focus the message field on `app.slack.com` after enabling the site. | Review and Copy. The route skips search, sent-message editing, and recognized mention and emoji controls. |

This build uses host-provided page markers to recognize the compose fields. If
the markers are unavailable, TypeOn leaves the field unchecked. It checks the
draft identity again before presenting or copying a suggestion. Edits, focus
changes and in-page navigation clear the old review. Live coverage for Gmail
inline replies and pop-outs, confidential mode, and Slack channel, DM and
thread composers is pending. [Gmail compose](https://support.google.com/mail/answer/9259768?hl=en)
· [Gmail confidential mode](https://support.google.com/mail/answer/7674059?hl=en)
· [Slack message fields](https://slack.com/help/articles/201457107-Send-and-read-messages-in-Slack)

Run `node --test apps/browser/policy.test.mjs` after the build.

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
