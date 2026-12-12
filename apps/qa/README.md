# Local review checks

## Check the Windows workspace source offline

From the repository root run `./apps/qa/verify-workspace-source.ps1` in PowerShell. It reads the launcher XAML and C# files without starting the app or requesting a build. It checks control labels, handler references, headings, live status attributes and theme colors. The project checks for at least 3 to 1 contrast for the editor outline and 4.5 to 1 for brand text.

For the live review pass, change Windows text size while Proofread is open. At the same window width, the editor and suggestions should stack when both no longer fit. Repeat with the shortcut fields in Preferences. Check that neither page scrolls horizontally. In a contrast theme, focus the editor, move to a suggestion and confirm the draft is drawn only once. With animations off, check that the status remains readable without a moving progress bar.

## Verify packaged files offline

After building the browser, Word and Google Docs packages with `-Offline`, run `node apps/qa/verify-packages.mjs` from the repository root. This needs no server or account. It compares both browser manifests, popup controls, styles, scripts and policy files against the source. It follows local imports and worker references from the Word task pane and report, checks the packaged module list, and verifies the Docs sidebar, server script and pairing extension. It also checks page assets, label targets and shared styles. It compares each packaged checker with the release Wasm build. All four copies run the same spelling, grammar, tone and UTF-16 checks in US English and automatic language mode. The checks apply the highest-ranked suggestions, verify the entire sentence and check it again for unwanted follow-up edits. Add input and expected text to `fixtures/everyday-english.tsv` to exercise the same examples in Rust. Use identical columns for text that should stay unchanged.

## Simulated host layout and keyboard checks

Build each companion with the build.ps1 scripts in apps/browser, apps/word and apps/google-docs. From the root, run `node apps/qa/serve-review.mjs`. Open its loopback URL and choose **Run checks**. Keep this tab focused. Restart the server after a rebuild. It stops automatically after 15 minutes.

The packaged panes use synthetic Office and Apps Script data. The page simulates extension services and retains a test-only handle to the closed browser card. It checks dismissal focus, button names, horizontal overflow at 240 and 300 CSS pixels, root text at 100%, 150% and 200%, contenteditable formatting, native undo and field exclusion. To check keyboard review, focus the sample text after completion and use Alt+Shift+R, Alt+Shift+D, Alt+Shift+U and Alt+Shift+Enter. The first sentence should stay bold and change to “We were ready.”

Live host permissions, system display scaling and screen reader speech require separate testing.
