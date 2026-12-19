# Local review checks

## Run the isolated JavaScript checks

This selection uses Node 24 and local fixtures. Run it from the repository root in PowerShell. It covers simulated browser, Docs and Word actions, source markup, checker startup and memory handling, English evaluation inputs and request handlers. The handlers use in-memory streams, stub responses and an in-memory SQLite database. The checker tests use simulated exports. No compiled checker, server, installed editor or account is needed.

```powershell
$omit = 'packaged|real WebAssembly|proxy forwards|HTTP boundary|label change during capture|change after capture|revoking a pending POST|direct report publishing|isolated Canvas handoff'
$tests = @(
    'apps/browser/policy.test.mjs', 'apps/browser/popup.test.mjs', 'apps/browser/background.test.mjs',
    'apps/google-docs/accept.test.mjs', 'apps/google-docs/native.test.mjs', 'apps/google-docs/popup.test.mjs',
    'apps/word/ai-text.test.mjs', 'apps/word/authorship.test.mjs', 'apps/word/knowledge.test.mjs',
    'apps/word/sensitivity.test.mjs', 'apps/word/source-matches.test.mjs', 'apps/word/guide.test.mjs',
    'apps/word/recovery.test.mjs', 'apps/word/checker.test.mjs', 'apps/word/word-adapter.test.mjs',
    'apps/windows/qa/personal-voice/voice-edits.test.mjs',
    'apps/qa/handlers.test.mjs', 'apps/qa/companion-source.test.mjs',
    'services/ai-text/estimate.test.mjs', 'services/authorship-reports/report.test.mjs',
    'engine/evaluation/jfleg/evaluate.test.mjs', 'engine/evaluation/inputs.test.mjs'
)
node --import ./apps/qa/offline-guard.mjs --test --test-reporter=spec --test-skip-pattern=$omit @tests
```

The filter uses test names. Recheck the selection when adding or renaming tests that need a host, server or compiled assets. The preloaded guard throws on unmocked global fetch, TCP connection and listener calls. Its protection is limited to these APIs in the test processes.

## Check the Windows models in memory

Use a fresh PowerShell 7.5 or later process for each script. The scripts use the bundled Roslyn compiler to run selected production types in memory. They leave the Windows project, native checker and installed editors untouched.

- The draft check covers edit ordering, stale text, UTF-16 boundaries, previews and dismissal history.
- The checker script exercises the managed response parser and the paragraph queue with injected callbacks. The native client is replaced by a stub that fails on use. Node 24 prepares synthetic replies from the English and multilingual labels. The script compares JavaScript substitution with Windows draft and document edits. Measuring correction accuracy still requires a built engine.
- The layout check supplies synthetic times, text scales and display dimensions to the production launcher timing, placement and sizing code. It covers motion changes and timer deadlines without rendering any controls.

```powershell
$env:POWERSHELL_TELEMETRY_OPTOUT = '1'
$env:POWERSHELL_UPDATECHECK = 'Off'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
pwsh -NoLogo -NoProfile -NonInteractive -File ./apps/qa/verify-draft-model.ps1
pwsh -NoLogo -NoProfile -NonInteractive -File ./apps/qa/verify-checker-model.ps1
pwsh -NoLogo -NoProfile -NonInteractive -File ./apps/qa/verify-layout-model.ps1
```

Run the full Windows build and test suite separately when the required SDK and testing permissions are available.

## Check the Windows workspace source offline

From the repository root run `./apps/qa/verify-workspace-source.ps1` in PowerShell. It reads the launcher XAML and C# files without starting the app or requesting a build. It checks control labels, handler references, headings, live status attributes and theme colors. The project checks for at least 3 to 1 contrast for the editor outline and 4.5 to 1 for brand text.

For the live review pass, change Windows text size while Proofread is open. At the same window width, the editor and suggestions should stack when both no longer fit. On a narrow pane, check that the suggestion picker spans the row, the arrows appear below it and the position updates as you navigate. Repeat the resize check with the shortcut fields in Preferences. Check that neither page scrolls horizontally. In a contrast theme, focus the editor, move to a suggestion and confirm the draft is drawn only once. With animations off, confirm that the status remains readable without a moving progress bar and the launcher stops announcing analysis after a quick check.

## Verify packaged files offline

After building the browser, Word and Google Docs packages with `-Offline`, run `node apps/qa/verify-packages.mjs` from the repository root. This needs no server or account. It compares both browser manifests, popup controls, styles, scripts and policy files against the source. It follows local imports and worker references from the Word task pane and report, checks the packaged module list, and verifies the Docs sidebar, server script and pairing extension. It also checks page assets, label targets and shared styles. It compares each packaged checker with the release Wasm build. All four copies run the same spelling, grammar, tone and UTF-16 checks in US English and automatic language mode. The checks apply the highest-ranked suggestions, verify the entire sentence and check it again for unwanted follow-up edits. Add input and expected text to `fixtures/everyday-english.tsv` to exercise the same examples in Rust. Use identical columns for text that should stay unchanged.

## Simulated host layout and keyboard checks

Build each companion with the `build.ps1` scripts in `apps/browser`, `apps/word` and `apps/google-docs`. Use `-Offline` with cached Cargo dependencies.

For an automated run, use Node 24 and an installed Chrome or Edge. The optional QA dependency drives the installed browser. It does not download a browser. Run the following in PowerShell from the repository root with the npm packages cached. For an initial dependency restore with registry access, omit `--offline` from the install commands.

```powershell
npm.cmd ci --prefix apps/qa --offline --ignore-scripts --no-audit --no-fund
node apps/qa/verify-review.mjs
```

Set `TYPEON_BROWSER` to `msedge` to use Edge. Chrome is the default. Each run starts a short-lived fixture on 127.0.0.1 and uses disposable browser contexts. The page blocks off-origin requests and substitutes a local clipboard stub for Copy. It runs in light, dark with reduced motion, and forced colors. The keyboard checks exercise dismissal, restoration, accepting a correction, native Undo and a narrow textarea with different errors on two lines. A word occupying an entire bold run must offer Copy only and preserve its markup.

The Word pane checks use simulated Office APIs. The desktop protection fixture checks that review and navigation remain available when editing is restricted, changes to protection refresh the current preview on focus, and a restriction imposed just before Accept prevents the edit. Run the protected document procedure in [Windows QA](../windows/qa/README.md) for real Word behavior.

The simulated Word host exercises Improve on a selection and a paragraph, dismissal and restore, focus, cancellation, and a selection event during a write. It uses the packaged checker and pane. These tests do not establish behavior in a hosted Office.js session.

For a manual run, use `node apps/qa/serve-review.mjs`. Open its loopback URL and choose **Run checks**. Keep this tab focused. Restart the server after a rebuild. It stops automatically after 15 minutes.

The packaged panes use synthetic Office and Apps Script data. The page simulates extension services and retains a test-only handle to the closed browser card. It checks dismissal focus, button names, horizontal overflow at 240 and 300 CSS pixels, root text at 100%, 150% and 200%, contenteditable formatting, native undo and field exclusion. To check keyboard review, focus the sample text after completion and use Alt+Shift+R, Alt+Shift+D, Alt+Shift+U and Alt+Shift+Enter. The first sentence should stay bold and change to “We were ready.”

Live host permissions, system display scaling and screen reader speech require separate testing.

## Unpacked Edge companion

After the offline browser build, use Node 24, the same Playwright Core installation and an installed Edge or Chrome. From the repository root run `node apps/qa/verify-extension.mjs`. This check defaults to `msedge`. Set `TYPEON_BROWSER` to `chrome` for Chrome. Edge loads the unpacked extension from the command line. Chrome uses `Extensions.loadUnpacked` over Playwright’s private pipe with extension debugging enabled only in the disposable test process.

The first temporary profile loads the unmodified Chromium package. It checks that the worker starts without granted sites, registered scripts or saved settings. The second profile loads a disposable copy. Its manifest replaces optional site permissions with access only to `http://127.0.0.1/*`. The bundled scripts and Wasm are unchanged. Playwright supplies two synthetic pages at different ports without a server. The test opens the extension popup as a page, enables checking, applies a correction with the keyboard, uses native Undo and verifies the worker denies access on the other port and after exclusion. It also corrects the second of two identical typos after an emoji in differently formatted sentences. It checks the collapsed caret, the first sentence, emphasis, a neighboring field and native Undo.

The final check holds the browser's actual permission result inside the temporary worker until the popup closes. It verifies that the site stays disabled while the result is pending, then releases the result and checks activation and reload without a second click. This exercises popup closure using the loopback grant. The interactive test below also covers the browser's own permission dialog.

For a real permission prompt, run `node apps/qa/verify-extension.mjs --interactive`. This uses a single disposable profile with the unmodified package. The test sets the desktop exclusion preference in that profile only. Open the Extensions menu on the synthetic page, choose TypeOn Companion and click **Enable this site** once. Confirm the browser's additional permission for 127.0.0.1. Temporary access to the active tab alone does not enable checking. Leave the test window open while the script verifies the saved origin, correction, Undo, page reload and isolation of a second port. It revokes the test grant and verifies removal of the saved preference. The test page reports when the worker receives Enable. This does not indicate approval. The disposable profile closes on completion, after 15 minutes without Enable, or after a further 15 minutes without a grant. If no dialog appears, check the page status and the Chrome toolbar before retrying.

To test recovery after denial, use `node apps/qa/verify-extension.mjs --interactive --decline-first`. Deny the first request and wait for the page to confirm that no host grant, saved site, registered script or visible checker remains. Reopen the popup, enable the site and allow the second request. The test observes the actual permission result in the temporary worker and continues through the same correction, Undo and revocation checks. It leaves the packaged manifest and normal browser profile alone.

## Firefox companion

Build with `./apps/browser/build.ps1 -Offline`. In a Python environment with Selenium 4.55, set `FIREFOX_BINARY` and `GECKODRIVER` to the full paths of Firefox and Mozilla's geckodriver. Run `python apps/qa/verify-firefox.py`. Tested with Python 3.11, Firefox 162.0.1 and geckodriver 0.37.1.

The check opens a temporary headless profile and installs the unmodified extension first. It then replaces it with an instrumented copy restricted to HTTP loopback. The temporary background page opens the packaged popup in a new frame for each visit. It uses the desktop checkbox, finishes activation with a preexisting grant, checks both Enter keys, the second typo after emoji, emphasis, caret placement and native Undo, removes the dynamic registration and reconnects through the popup. Reload checks verify both recovery and exclusion. This does not exercise Firefox's toolbar permission dialog or change a regular profile.

## Full local JavaScript suite

The full suite adds the packaged checker, citation formatting and service tests to the isolated subset above. The service tests use temporary local HTTP listeners, synthetic documents, test keys and stub models. The loopback guard requires explicit `127.0.0.1` addresses for Node fetch, TCP connections and listeners. Use the isolated suite above if all listeners must be disabled.

```powershell
npm.cmd ci --prefix services/source-matches --offline --ignore-scripts --no-audit --no-fund
$tests = @(git ls-files -- ':(glob)**/*.test.mjs')
node --import ./apps/qa/loopback-guard.mjs --test --test-reporter=spec @tests
```
