# 1. Build the floating widget and the first correction

[Build plan](README.md) · Next: [Rust engine and native bindings](02-shared-rust-engine.md)

**Deliverable.** A writer in a real Windows editor can open a suggestion by mouse or keyboard, accept or dismiss it, and continue typing at the same place. Use the [Windows test matrix](08-windows-test-matrix.md) to record the external app and field that passed.

## 1. Create the Windows app and test host

1. Create a Git repository with `apps/windows`, `engine`, and `fixtures`. Commit one sentence fixture and the expected correction. Create a C# WinUI 3 desktop application using Visual Studio and the Windows App SDK. Install the Rust toolchain and add the small interface in [step 2](02-shared-rust-engine.md).
2. Give the app a Windows notification-area icon. Add **Enable checking**, **Pause for one hour**, **Settings**, and **Quit**. Keep the process available when the user closes a suggestion card. Expose a keyboard command to open the assistant.
3. Create a tiny Windows test editor window in a **separate test process**. Provide a plain editable field, a wrapped paragraph, and a password field. Use this to debug the UI and native bridge repeatably. Also open Windows Notepad to verify the real integration during the same milestone.

## 2. Find the current text field

Listen for UI Automation focus changes on a dedicated COM multithreaded-apartment worker. Query the focused editable element and its supported patterns. Track its process, window, and element identity. Subscribe to text and selection events only for the current target.
Read the active paragraph around the caret or selection using `TextPattern` or `TextPattern2` where available. Limit waits on slow providers and keep all provider calls off the UI thread.

Filter excluded apps, protected fields, and your own UI **before requesting text**. If an elevated or protected host denies access, show its unavailable status and keep the built-in demo usable. If a host exposes only field bounds, that may position a badge but cannot position an underline. In a browser, checking a per-site exclusion requires a trustworthy origin. Delegate to a site-aware companion when the native client cannot determine it. [Windows UI Automation threading](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-threading)

## 3. Show a badge without interrupting typing

- **Windows.** Use a small borderless overlay window identified by its native window handle. Show it without activation. A Win32 nonactivating tool window is suitable for the passive badge. Use WinUI for the interactive card and Windows Composition for its opacity and movement. Keep the host window identity while the card is open.
- **Focus.** Save the target editor before activating the keyboard-accessible review panel. The passive badge and paint-only underline overlay must leave typing focus in the host.
- Anchor the badge to a visible corner of the active field, clamp it to the current display, and move it when the field moves. Provide a drag handle and save the chosen corner per app. Hide the badge on unrelated focus, minimized or obscured target, or loss of access. Focus inside your own review card keeps the saved target alive for revalidation.
- **Try it.** Type a sentence continuously while the badge appears. Every letter must reach the editor. Open the card with the shortcut, press Escape, and continue typing at the same position. Test dragging the badge away from a send button. [Windows extended window styles](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles)

## 4. Run one correction and map its range

Pass a paragraph snapshot and its revision to Rust. For the demo fixture use a deliberately narrow rule matching “We was ready.” Return **was → were** with range `[3, 6)`. Also test “We was ready. I was ready.” Only the first *was* should be marked. The adapter maps the engine’s UTF-16 range back to a native range and verifies that its text and surrounding context match. The [engine contract](02-shared-rust-engine.md) defines indexing, staleness and cancellation.

## 5. Draw the underline where the word is now

Clone a native text range for the paragraph, move its endpoints to the flagged span using the host’s actual text units, then verify its text. Call `GetBoundingRectangles()` for the nonempty range. Empty results mean there is nothing reliable to paint. UI Automation uses physical screen coordinates. Convert once to the target overlay’s coordinates under the current monitor DPI.

Paint only the visible segments in a transparent, nonactivating, click-through drawing window. Put the squiggle near the bottom of each reported text rectangle. Clip it to the visible editor and suppress it if visibility is uncertain. Refresh on scroll, zoom, layout, display, or focus changes. Coalesce refresh requests and use a bounded foreground-only refresh when a host lacks dependable scroll events. A stale geometry result should never repaint an old editor. [Windows range rectangles](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomationtextrange-getboundingrectangles) · [Windows screen scaling](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-and-screen-scaling)

## 6. Make the card reachable

Build the badge path first. Clicking its count or using the shortcut opens a card with the original text, replacement, explanation, **Accept**, and **Dismiss**. Escape closes it. Dismissing hides that issue in this occurrence until the text changes. Restore focus only while the user is returning to the original editor.

For direct underline interaction, use a host annotation when available. In a generic overlay, keep drawing click-through and use a small interactive target over the squiggle strip, or a hover affordance beside it. Do not cover the whole word with a button that intercepts ordinary caret placement or text dragging. Expose every action through the keyboard-accessible card. Animate card opacity and a small translation. Geometry tracks the text immediately.

## 7. Apply once and preserve native Undo

1. Capture a single-use action ID, editor and paragraph identity, revision, original range, surrounding text, and replacement. On **Accept**, reopen the *same* target and reread it. If the document, selection target, or source text changed, discard the action and recompute. A user switching to another document cancels the pending action.
2. On **Windows**, the UI Automation text pattern supports reading and selection. For a certified standard Win32 Edit control, verify the actual class and HWND, translate to that control’s indices, then use `EM_SETSEL` and `EM_REPLACESEL` with the undo flag enabled. Use bounded calls. This route applies only to compatible controls. Modern Notepad builds may use a different control. For Word, use the range replacement in [host integrations](03-host-integrations.md). [UI Automation text capabilities](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-textpattern-overview) · [Set selection](https://learn.microsoft.com/en-us/windows/win32/controls/em-setsel) · [Replace selection and enable Undo](https://learn.microsoft.com/en-us/windows/win32/controls/em-replacesel)
3. For a custom editor without a verified replacement and Undo route, offer **Copy suggestion**. Preserve the user’s clipboard until they explicitly choose Copy.
4. Reread the paragraph after the edit. Confirm exactly one intended change, clear the mark, and request a fresh analysis. If an operation times out after dispatch, reread before any retry. Where two distinct strings could both reflect other user edits, return to review. Whole-field replacement is unsuitable for a rich-text edit.

## 8. Recover from common failures

| What happened | User-visible behavior |
|---|---|
| Text available, word geometry missing | Show the issue in the badge’s review list. |
| Exact replacement or native Undo unproven | Show **Copy suggestion**. The user decides where to paste. |
| Field is protected or excluded | Hide the badge and clear the context without reading the field. |
| User accepts twice, changes documents or keeps typing | Invalidate an old action, show the current suggestions, and preserve the new text. |
| Host becomes inaccessible, is blocked, or closes | Hide overlays, detach observers and clear pending text. Show the access or policy status in Settings. |

## 9. Pass the first milestone

Test in Windows Notepad or another identified external Windows editor. Also run the deliberately unsupported fixture. Record host versions, display scaling, operation chosen, and pass/fail in the [host matrix](03-host-integrations.md).

- Type “We was ready.” Continue typing while the badge appears. Click the badge and inspect **was → were**. Repeat using the keyboard, then dismiss.
- Wrap a flagged phrase across two lines, scroll it out of view and back, and move the window between displays. The underline disappears and reappears under the right characters.
- Accept a fresh correction, verify only the intended occurrence changed, press Ctrl+Z in the editor, and verify the exact original text plus adjacent formatting.
- Leave the card open, change the paragraph or switch documents, then try the old action. Verify that neither document receives it.
- Block the active application, focus a password field, and quit the host mid-check. Confirm that no text is read from a protected field and no overlay remains.

Only label an editor **inline editing supported** after all applicable checks pass. A successful test in the fixture is sufficient to debug the adapter and insufficient to certify an external host.
