# TypeOn frame match audit

Date: 2026-12-06

Reviewed the five reference frames in `docs/design/frames/` against the Windows app surfaces.

The Writing tools, Preferences, Privacy and apps, and Connections pages were also checked in the rebuilt app. They use the same light canvas, card borders, section headings, and spacing as the reference workspace.

| Frame | Implemented alignment | Verification |
|---|---|---|
| `get-started.png` | Light app shell, large sample sentence with an inline correction cue, stacked Notepad and ChatGPT action rows, and a clear Proofread route. | Visually checked in the rebuilt app at 1440×900. |
| `proofread-workspace.png` | Light two-column draft and suggestions layout, category filter chips, Accept all, and revision-matched underlines while the editor is unfocused. | Visually checked in the rebuilt app with the two-suggestion fixture; both underlines returned after focus left the draft. Decoration is limited to drafts of 1,200 characters or fewer so it does not misalign on long or scrolled text. |
| `floating-review.png` | Borderless light review surface, blue Accept action, concise replacement preview, explanation access, and a clear Dismiss action. | Live-checked in the final standard Release build over the Notepad practice fixture. Ctrl+Shift+F7 at the paragraph with issues opened the populated card with two suggestions; category, replacement, Explain this fix, Dismiss, Accept, and “More actions” were visible, with secondary tools hidden. At the clean paragraph it showed the scoped no-suggestions state. Esc closed the card and the fixture text remained unchanged. |
| `review-card-motion.png` | The review card stays at its final position, and the correction preview’s background tint eases in over 180 ms. The text and controls appear at full contrast. | Windows’ animation preference and high contrast control whether the transition runs. The consolidated timing report records the earlier window lift and fade and the current preview transition. [Timing results](../../evidence/typeon-feature-batch/results.md) |
| `chat-workspace.png` | Chat is integrated into the app navigation workspace. The page has connection status, conversation space, quick actions, passage attachment card, and composer with inline Send. | Live-checked at full workspace size with a selected Notepad passage. The source and three-line preview were visible, “Attach text” changed it to an attached passage, and × removed it. Send stayed disabled and no request was submitted. The remove control initially showed a clipped label; it now renders × while retaining the accessible “Remove attached text” name and tooltip. |

## Additional UI surfaces

- **Inline suggestion dropdown:** Live-checked in Notepad with `Ctrl+Shift+F11`. It showed only the replacement option in a compact, borderless popup with rounded corners; there was no app header or close button. `Esc` closed it, and the Notepad fixture remained unchanged.
- **Whole-document review:** Live-checked in Notepad using a temporary `Ctrl+Shift+F1` binding, then removed. The card showed “Whole document · 2 paragraphs,” a category filter, both findings in the list, the selected replacement preview, and the review actions. `Esc` closed it; Notepad still contained the exact original two-paragraph fixture. The original frame set has no dedicated whole-document-review frame.

## Build

Final command:

```powershell
dotnet build apps/windows/TypeOn.slnx -c Release -p:Platform=x64 --no-restore -p:NuGetAudit=false
```

The December 6 visual audit ran from the standard Release output. The December 7 motion update passed the x64 build and Windows regression suite. Build warnings and assembly hashes are in the consolidated results. [Build and test results](../../evidence/typeon-feature-batch/results.md)

## Display and motion evidence

- **Cross-display underline movement passed TASK-07.** The recording shows the same underline settling on its original word after the editor moved from the 200% display to the 100% display. For the December 6 frame audit, Windows listed only the internal display, so the latest build was inspected on that display. [TASK-07 observations](../../evidence/TASK-07-underline.txt) · [Cross-display recording](../../evidence/TASK-07-cross-display.mp4)
- **The December 7 card passed movement pacing at both refresh rates.** The opaque card presented all 150 positions at each rate. Readable p95 was 117.120 ms at 60 Hz and 102.694 ms at 120 Hz, above the under-100 ms target. The November 30 build previously met that target at both rates. [December 7 timing](../../evidence/typeon-feature-batch/results.md#timing-diagnosis) · [November 30 timing](../../evidence/TASK-24-current-retest.md)
- The build still reports `NU1801` when NuGet is offline; it does not prevent the no-restore Release build.
