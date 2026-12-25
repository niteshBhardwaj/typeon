# Windows review and timing checks

For repeated tray testing, append `-Cycles 25 -ResourceLog ./reopen.csv` to the
`Test-TrayLifecycle.ps1` command below. Choose a new CSV path for each run.
`StartupMs` measures process launch through observed tray registration and
launcher visibility. The same value appears on every row for that process.
For startup comparisons, use one row per process and alternate build order.
`ReopenMs` measures repeat process launch through its exit and detection of
the original process's visible writing desk and reopen event. Both include
polling overhead. Neither measures time to first frame or controls OS caches.
After one second the test samples the original process's handles, threads,
private bytes and working set. Taskbar messages simulate registration recovery
without restarting Explorer.
Add `-IdleSeconds 60` to hide the desk after the final cycle and print process
CPU time, private bytes, handles and threads every 30 seconds for a minute.
This isolated draft-only profile excludes global editor monitoring.

The startup profile test holds an exclusions read open in a disposable local
pipe. It checks that the main thread answers a window message before releasing
the read and that a second launch still opens the original desk. It checks valid
and malformed rules with monitoring restricted to the synthetic editor. Both
profiles also include unreadable preferences to exercise their fallback values.

## Local review checks

After a Release x64 build, run the following in PowerShell from the repository root. Use a terminal with the Windows .NET 10 SDK and Desktop runtime available. The native check runs in the foreground and exits on its own. Keep the test window focused during each run.

```powershell
$release = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
dotnet "apps/windows/WritingAssistant.TestEditor/$release/WritingAssistant.TestEditor.dll" --verify-native-edit
if ($LASTEXITCODE) { throw 'Native edit verification failed.' }
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-StartupProfile.ps1 -AppPath "apps/windows/WritingAssistant/$release/WritingAssistant.exe"
if ($LASTEXITCODE) { throw 'Startup profile verification failed.' }
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-TrayLifecycle.ps1 -AppPath "apps/windows/WritingAssistant/$release/WritingAssistant.exe"
if ($LASTEXITCODE) { throw 'Tray lifecycle verification failed.' }
foreach ($theme in 'Light','Dark','System') {
    powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-DraftReview.ps1 -CheckNavigation -Theme $theme -AppPath "apps/windows/WritingAssistant/$release/WritingAssistant.exe"
    if ($LASTEXITCODE) { throw "Draft review failed for $theme" }
}
```

The draft-only test checks that the welcome screen explains why the Notepad sample is unavailable and that the built-in sample still works. It verifies that TypeOn saves welcome completion before exit. Use `-CheckReopen` to also test two independent desks, unsaved text, repeat activation, saving before exit and returning directly to the editor after a full restart.

With `-CheckNavigation`, the desk test opens all eight pages and uses the search box to select each of the six settings sections. It checks the compact and expanded layouts where available, then exercises local Snippets, personal voice, Workspace, guided writing while disconnected and keyboard focus on return.

Chat navigation checks all four quick actions for overlap, keyboard access to the feedback, connection and return buttons, and guidance when no service is connected. To stress the layout without changing Windows settings, build the normal Release app first. Then run the following with a new output directory.

```powershell
$probe = 'evidence/build/chat-labels'
./apps/windows/qa/Build-LargeLabelProbe.ps1 -OutputDirectory $probe
powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath "$probe/bin/WritingAssistant.exe" -CheckNavigation -Theme Dark
```

This test copy doubles selected explicit font sizes in the launcher and Chat, including the search field. The build redirects the compiler to temporary copies of three source files. It leaves the Release output and machine settings alone. Keep this diagnostic separate from Windows text scaling and screen-reader tests.

### Offline shared snippet and Chat permission checks

Build the regular Release app first. Use new output directories for the disposable test builds. Keep them out of release packages.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario SharedSnippets -OutputDirectory ./evidence/build/winui-snips
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario RestrictedChat -OutputDirectory ./evidence/build/winui-rchat
foreach ($theme in 'Light','Dark') {
    powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-snips/bin/WritingAssistant.exe -CheckSharedSnippets -Theme $theme
    if ($LASTEXITCODE) { throw "Shared snippets failed in $theme" }
    powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-rchat/bin/WritingAssistant.exe -CheckRestrictedChat -Theme $theme
    if ($LASTEXITCODE) { throw "Restricted Chat failed in $theme" }
}
```

SharedSnippets replaces the catalog and publish calls with an in-memory group and disables the periodic timer. Save triggers a refresh. The probe checks that Save personal copy writes only the edited template to the disposable profile under a separate keyword. It rejects a duplicate and preserves the shared draft for an explicit merge. It also checks outage recovery, keyboard focus after retry and a versioned save. Light mode downgrades permissions during shared save. Dark mode revokes edit access during the personal copy check. Both runs verify that the original personal copy is the only entry on disk.

RestrictedChat changes permissions during preflight and rejects any unexpected send in the local test provider. It checks prompt-only access, blocked passage commands, account denial, prompt retention, attachment removal and restoration of the attachment control. Real account policies and hosted sync require separate verification.

### Literal snippet picker

Build the Release app and test editor first. Close other TypeOn instances and leave the mouse and keyboard idle. Each command uses a new local profile and a disposable two-field editor. Add `-AppPath "path/to/WritingAssistant.exe"` to test a package.

```powershell
powershell.exe -NoProfile -File apps/windows/qa/Test-InlineReview.ps1 -CheckSnippet -Theme Light -OutputDirectory ./evidence/build/snippet-picker
powershell.exe -NoProfile -File apps/windows/qa/Test-InlineReview.ps1 -CheckStaleSnippet -Theme Dark -OutputDirectory ./evidence/build/snippet-stale
```

The first scenario types a backslash at a word boundary, clicks Insert snippet and checks the expansion, native Undo and the adjacent field. The second changes the selection before clicking Insert and expects an unchanged draft and a Copy button. Neither scenario writes to the clipboard. These switches run separately from the full inline correction test.

### Custom selection prompts

Build the Release app and test editor first. Close other TypeOn instances and leave the mouse and keyboard idle during these tests. Use fresh output directories.

```powershell
powershell.exe -NoProfile -File apps/windows/qa/Test-InlineReview.ps1 -OutputDirectory ./evidence/build/custom-offline -CheckOfflineCustom
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario CustomSelection -OutputDirectory ./evidence/build/winui-custom
foreach ($theme in 'Light','Dark') {
    powershell.exe -NoProfile -File apps/windows/qa/Test-InlineReview.ps1 -CustomFixture ./evidence/build/winui-custom/bin/WritingAssistant.exe -OutputDirectory "./evidence/build/custom-$theme" -Theme $theme
    if ($LASTEXITCODE) { throw "Custom selection failed in $theme" }
}
```

The standard disconnected run opens a custom tab under More and checks the connection prompt. The disposable build replaces the selection provider with a local substitute. It verifies the selected passage and saved instruction, streams partial text and deliberately returns after cancellation. The probe switches prompts, waits for late results and checks that only the newest result can be accepted. It checks one Undo and isolation of a second draft. Keep this fixture out of release packages. Live account and model behavior require separate verification.

For the slow selection scenario, set both `$env:TYPEON_QA_SLOW_SELECTION='1'` and `$env:TYPEON_QA_STALLED_SELECTION='1'` in the disposable test shell before running the theme loop. The provider waits 4.2 seconds before first text and 5.2 seconds before its next update. The test checks elapsed feedback, the stalled status, Cancel availability, hidden Copy and Accept actions and a return to streaming. These delays are synthetic.

### Selection preview timings

For selection timings run `./apps/windows/qa/Measure-SelectionLatency.ps1 -Trace <focus.tsv>` on a completed local opt-in trace. Use the recording machine's Stopwatch frequency with `-Frequency` if analyzing elsewhere. The CustomSelection test exports selection-timing.csv. FirstTextMs is the time from request until the first UI preview update. MaxStreamGapMs includes the final wait from the last update to completion. TotalMs ends at preview readiness, rejection, failure or no change, before any user acceptance. Nonstreaming actions have no first-text or stream-gap values. Interrupted requests have no total. A trace with dropped events is rejected. These are application timings and include local work. They do not measure provider-only latency or physical display time.

### Optional clipboard failure and retry checks

The correction fixture supplies two synthetic versions to the draft preview. It also simulates a masked response. Build it in a fresh directory after the standard Release build.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario Correction -OutputDirectory ./evidence/build/winui-correction
powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-correction/bin/WritingAssistant.exe -CheckCorrection -Theme Dark
```

Use `-CheckCopy` with `-CheckCorrection` to verify the exact text of each version. The test also selects the second version, accepts it, undoes it, checks that masked output cannot be applied and edits the draft to retire the preview. This fixture exercises local UI behavior only. Keep it out of release packages.

The same optional switch on `Test-InlineReview.ps1` checks Improve, Proofread, Shorten and the paragraph rewrite. On `Test-WindowsEditorReview.ps1 -Editor WordPad` it checks Copy across a formatting boundary. The default runs of both scripts avoid the clipboard.

Run `apps/qa/verify-workspace-source.ps1` to verify shared popup styles, their theme bindings and contrast ratios. Use explicit `-Theme Light` and `-Theme Dark` runs of the Chat fixture with `-CheckChatSizes` to check the rendered composer surface. Keep the test window unobscured for pixel checks. The probe checks process ownership and samples only the empty composer.

The isolated WriterReflow fixture uses F8 to switch between the real work area and a 360 by 400 pixel area without opening another control. It exercises three round trips with a wrapped prompt, checks focus and original positioning, then checks native insertion and Undo. It leaves Windows settings alone. Physical monitor transitions still need separate testing.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario WriterReflow -OutputDirectory ./evidence/build/writer-reflow
./apps/windows/qa/Test-WriteWithTypeOn.ps1 -AppPath ./evidence/build/writer-reflow/bin/WritingAssistant.exe -OutputDirectory ./evidence/build/writer-reflow/light -CheckReflow
./apps/windows/qa/Test-WriteWithTypeOn.ps1 -AppPath ./evidence/build/writer-reflow/bin/WritingAssistant.exe -OutputDirectory ./evidence/build/writer-reflow/dark -CheckReflow -Dark -Rtl -AtEdge
```

`Test-WriteWithTypeOn.ps1` checks the writer surface against Light, `-Dark` or the current Windows high-contrast window color. It leaves desktop settings unchanged. The isolated HighContrast fixture exercises application logic and keyboard focus without changing Windows. A real contrast theme is needed to validate how Windows resolves system brushes.

Use `-CheckChatSizes` with Test-DraftReview.ps1 and the disposable Chat build to check the newest reply's Copy button against the composer at four window sizes and verify Jump to latest. Use `-CheckRunningApps` on a desktop with another window open to test the Privacy picker at both navigation widths. The test does not record process names.

Add `-CheckCopy` to a `Test-DraftReview.ps1` run with `-CheckChat` or `-CheckGuided` on the corresponding disposable build. On a regular Release build, `-CheckCopy` enables navigation and checks the saved test snippet. Without this switch, these tests leave the clipboard alone.

This option temporarily replaces the Windows clipboard with synthetic text. Prefer an empty clipboard and avoid copying anything during the run. The snippet may appear in clipboard history. The probe holds a lock during the first Copy, checks the error message, releases the lock and verifies the exact text after retry. It snapshots supported text formats and Chromium source metadata in memory only, refuses unsupported formats and verifies restored bytes. If the clipboard no longer contains the expected test phrase, the probe leaves it alone and fails. An interrupted run may leave the test phrase on the clipboard.

### Offline Guided Writing checks

After the normal Release build, create a disposable copy in a new directory. This copy replaces the provider in the tool launch code. It uses synthetic text and does not need a signed-in account.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario Guided -OutputDirectory ./evidence/build/winui-guided
foreach ($theme in 'Light','Dark') {
    powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-guided/bin/WritingAssistant.exe -CheckGuided -Theme $theme
    if ($LASTEXITCODE) { throw "Guided Writing test failed in $theme" }
}
```

The probe requires a local fixture marker before entering text. For both Rubric feedback and Cover letter it cancels one delayed reply, edits the source during another request and verifies that the newest reply survives both late completions. It checks keyboard focus, read-only output, removal of stale results after criteria changes, timeouts, empty replies and access loss. The probe checks the Copy button without writing to the clipboard. Keep this build out of release packages. Provider authentication, content filtering and real account policy changes require separate tests.

For the enlarged-text check, use a fresh directory with `-Scenario GuidedLarge` and run the corresponding executable with `-CheckGuidedLarge` in each theme. This variant sets the text fields, action buttons and status to 28 effective pixels. The rubric uses the available space and the cover letter uses a viewport limited to 340 by 400 effective pixels. The probe verifies visible focus targets and feedback after scrolling. It leaves system text size unchanged. Run desktop tests one at a time to avoid competing for focus.

### Offline Chat keyboard and history checks

Build the normal Release app first. Use a fresh output directory for this disposable fixture.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario Chat -OutputDirectory ./evidence/build/winui-chat
foreach ($theme in 'Light','Dark') {
    powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-chat/bin/WritingAssistant.exe -CheckChat -Theme $theme
    if ($LASTEXITCODE) { throw "Chat test failed in $theme" }
}
```

The test checks for a fixture marker before entering any text. The first local request waits for cancellation, the second returns a timeout and subsequent requests return a fixed reply. Windows UI Automation checks focus, prompt retention, retry, status text, numbered Copy buttons, removal of the oldest exchange and New chat. The test leaves the clipboard untouched. The fixture replaces the provider in a temporary source copy and must stay out of release packages. Connected provider behavior and screen-reader speech require separate testing.

### High contrast, reduced motion and tray recovery

Build each disposable fixture in a new directory after the normal Release build. Keep the resulting binaries out of release packages.

```powershell
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario HighContrast -OutputDirectory ./evidence/build/winui-hc
powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/winui-hc/bin/WritingAssistant.exe -CheckContrast -CheckReopen -Theme Light
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario ReducedMotion -OutputDirectory ./evidence/build/no-motion
powershell.exe -NoProfile -File apps/windows/qa/Test-DraftReview.ps1 -AppPath ./evidence/build/no-motion/bin/WritingAssistant.exe -CheckNavigation -CheckReopen -Theme Dark
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario TrayOutage -OutputDirectory ./evidence/build/tray-outage
powershell.exe -NoProfile -File apps/windows/qa/Test-TrayLifecycle.ps1 -AppPath ./evidence/build/tray-outage/bin/WritingAssistant.exe -CheckOutage
```

The HighContrast fixture exercises TypeOn's contrast logic using the current Windows system colors. It makes the disconnected Chat prompt focusable and read-only in the test copy with sending disabled. The test follows keyboard focus into and out of the prompt at both window widths. It checks the outline's dimensions, stroke width, system text brush and pointer transparency. Windows contrast themes, system resource overrides and screen-reader speech still require device testing. Use a directory such as `winui-hc` because Windows treats a folder beginning with `contrast-` as a resource qualifier.

The motion fixture disables the shared TypeOn motion setting for the launcher, workspace, draft progress and review scrolling. Windows settings and built-in control animations remain unchanged. The tray fixture rejects seven registration attempts only for a disposable draft session. Allow about 130 seconds for the launcher check, real retry timers and eventual Windows registration. The test validates the retry intervals before it sends any taskbar messages. Explorer stays running.

The `-CheckFilePickers` navigation run also selects a zero-byte .exe placeholder in the disposable test directory. It confirms that Privacy queues the executable name without the directory. Nothing is executed.

Add `-CheckWorkspaceRecovery -CheckFilePickers` to verify restart recovery and the live Pause and Resume controls. The disposable draft session gives the worker three seconds after processing the first of two sources. The test pauses during that interval, verifies the saved task remains paused beyond the delay, then resumes and checks both results before approval. Normal app sessions have no checkpoint delay.

The test editor runs the local checker and applies a correction to the second repeated word after an emoji. It checks the Windows Undo buffer, stale snapshots, duplicate dispatch and protected fields in its own controls. Starting the fixture with a hidden window can prevent focus and invalidate the check.

The tray test uses Windows PowerShell 5.1 and a disposable profile. It sends two taskbar recreation messages only to that profile, checks close and reopen, and invokes Quit through the native menu's accessibility interface. It leaves Windows Explorer running. An opt-in focus trace reports registration, hiding, reopening and clean shutdown. A missing shutdown event alone cannot identify the cause of an exit.

The draft review test also opens **Preferences → Appearance and launcher → Quit TypeOn**, cancels and checks the full draft before discarding the test changes and verifying a clean exit. With `-CheckReopen`, it saves the draft on exit and verifies the exact title and text on disk.

The draft review script opens an isolated TypeOn profile with external checking disabled. It checks the sample, resize controls when available, filter counts and focus, dismiss and restore actions, native draft Undo and Redo, live checking, settings navigation and local validation of incomplete credentials. It also checks that accepting both suggestions in “It is late. do she needs help?” produces “It is late. Does she need help?” and that one Undo restores the original.

Add `-CheckReopen` to open a second test profile, relaunch the first and check that focus returns to its unsaved draft with the suggestions intact. The test reserves the second profile's activation mapping name with a temporary event. The second profile must still open and report that the optional mapping was unavailable.

## Write with TypeOn

Run each check separately with other TypeOn instances closed. Use a new output directory for each run. The regular test restricts capture to the synthetic editor. It hovers and clicks the writing dot, checks that the prompt survives a Connections warning, inserts two lines, verifies focus and undoes once.

| Switch | Path |
| --- | --- |
| `-Desk` | Blank private desk |
| `-Desk -DeskCycles 1000` | Repeated open, focus and close. Checks discarded prompt and preview Undo isolation and records handles, memory and observed focus latency. |
| `-Desk -DeskInsertCycles 100` | Distinct two-line drafts with exact readback, focus return and a single Undo per insertion. |
| `-Launcher` or `-Standalone` | Floating launcher with a captured editor or an unbound draft |
| `-Standalone -LauncherCycles 100` | Alternate Back and Close. Verify empty prompts, focus return to Write for another app and no unintended requests. Record handles and private memory. |
| `-DotCycles 40` | Fill and empty the synthetic native field. Require the marker to disappear and return without launching a writer. |
| `-CheckLiveRegion` | Receive the exact starter instruction and polite live setting via an app-scoped UI Automation listener. Use alone or with `-Desk`. Actual reader speech needs a separate listening check. |
| `-Dark` | Dark theme |
| `-InvokeDot` | UI Automation invocation |
| `-Tap Touch` or `-Tap Pen` | Use x64 Windows synthetic pointer input on the disposable editor. Park the mouse away from the marker, tap its center once and require one writer before continuing the insertion and Undo checks. Physical digitizer behavior requires a separate test. |
| `-Rtl` | Use a right-to-left native multiline field. Verify the marker on the right and check the logical order of Arabic, Hebrew, Latin letters and digits through insertion and Undo. |
| `-AtEdge` | Place the fixture against the screen's left edge, or right edge with `-Rtl`. Verify that the dot moves above the field and stays aligned to the starting side. |
| `-HoverOnly` | Verify that the writer stays hidden, the pencil shrinks back to a clickable dot on pointer exit, and typing dismisses it without losing focus or starting a session or AI request. |
| `-Stale` | Changed destination with copy recovery |
| `-SimulatedProvider -DuringGeneration SwitchField` | Move focus to a second native editor while the provider is waiting. Require cancellation, unchanged fields and retained manual Copy after a late reply. |
| `-SimulatedProvider -DuringGeneration EditAndClear` | Populate and clear the original editor during generation. An empty field must not regain insertion permission for the old draft. |
| `-SimulatedProvider -DuringGeneration SessionLock` | Simulate lock, remote disconnect, reconnect and unlock in the isolated writer. Require cancellation, an empty new session, successful fresh insertion and one Undo. Also supports `-Desk` and `-Launcher`. |
| `-SimulatedProvider -DuringGeneration RapidUnlock` | Deliver lock and unlock before queued cleanup runs. Check that old and interrupted inference permissions stay invalid after recovery, then insert and undo a fresh draft. Also supports `-Desk` and `-Launcher`. |
| `-ResumeConnections` | Open Connections from an external field, or add `-Desk` or `-Launcher`. Check prompt and preview restoration with Copy and no stale insertion target. |
| `-Desk -ResumeConnections -LockWhilePaused` | Simulate lock and unlock while the writer is paused. Resume must disappear. Add `-LiveLock` to wait for a real lock instead. After READY press Win+L, wait five seconds and unlock privately within five minutes. The test requires ordered session events with no draft request. |
| `-Desk -LiveLock` | Use a regular build and a disposable desk profile. Wait for READY, press Win+L, then unlock privately within five minutes. Leave the writer alone while the test checks Windows session events, empty prompt and preview Undo histories, fresh insertion and one Undo. No provider is needed. |
| `-Desk -WindowLock` | Send synthetic WM_WTSSESSION_CHANGE messages only to the disposable desk window. Exercise the native handler and the same recovery checks without locking Windows. Only LiveLock tests actual OS delivery. |
| `-CopyOnly` or `-HideApp` | App-specific insertion restriction or dot suppression |
| `-NoDot -Shortcut` | Keyboard-only access while the dot is disabled |

```powershell
powershell.exe -NoProfile -File apps/windows/qa/Test-WriteWithTypeOn.ps1 -OutputDirectory evidence/build/check-writing
powershell.exe -NoProfile -File apps/windows/qa/Test-WriteWithTypeOn.ps1 -Rtl -AtEdge -Dark -OutputDirectory evidence/build/check-writing-rtl-edge
pwsh -NoProfile -File apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario Writing -OutputDirectory evidence/build/mock-writing
powershell.exe -NoProfile -File apps/windows/qa/Test-WriteWithTypeOn.ps1 -SimulatedProvider -AppPath evidence/build/mock-writing/bin/WritingAssistant.exe -OutputDirectory evidence/build/check-provider
```

The isolated fixture injects a deterministic provider into a separate build. It exercises editable starter placeholders, service errors, late responses, cancellation, edited versions, Ctrl+Enter and revisions offline. Add `-Desk` to check that closing during generation and reopening discards the old response and suggestions. Keep the fixture out of releases.

Use the same isolated build and a fresh output directory for each `-DuringGeneration` run. The session fixture calls TypeOn's session handler directly. It never locks the computer or disconnects a Windows session. Actual delivery of Windows session events needs a separate interactive check.

The Writing fixture also uses F8 and F9 to simulate the start and end of text composition in the prompt. The probe verifies that Ctrl+Enter and Escape do not submit or close the writer while composition is active, then exercises normal shortcuts. These keys exist only in the isolated test build. Verify candidate selection and cancellation separately with a real input method.

For Notepad, use `Test-WindowsEditorReview.ps1 -Editor Notepad -CheckBlankWriting -WritingCycles 100` with a fresh `-OutputDirectory` and the tested executable’s `-AppPath`. The default is one cycle. The test verifies the active scratch tab, exact text and the app’s completed readback before Undo. Leave the editor focused. For T3 Code, use the authorized empty composer procedure with `-CheckBlankWriting`. That check uses the clipboard and leaves its sample unsent.

Use `Test-InlineReview.ps1 -ClarityCycles 18` with a separate output directory to switch between two visible spelling and clarity marks, accept a specific alternative and undo it. Compare `Measure-Idle.ps1` with and without `-NoWritingDot` on the same build and sample duration. Only compare uninterrupted runs. The desk’s `open-ms.txt` includes UI Automation polling and measures time to observed prompt focus. First-frame rendering needs separate instrumentation.

For a read-only live dot check, run `Test-LiveWritingDot.ps1 -Editor chrome` in Windows PowerShell with one TypeOn instance. Focus an empty message body and leave the pointer away from the dot. The check requires three consecutive samples of TypeOn's accent inside its own hit-tested marker. It checks the foreground process only, so the tester must confirm the intended site. It neither reads the page nor saves screenshots. The same check supports `notepad` and `'T3 Code (Beta)'`. Add `-WaitForWriter -TimeoutSeconds 100` to check the opening transition. Wait for the painted-dot PASS before clicking the pencil, then leave the prompt untouched for five seconds. The probe checks focus and hit testing across the prompt three times. Switching back to the terminal or clicking before the dot check finishes can prevent a measurement.

For a T3 preview check without clipboard access, use `Test-T3Composer.ps1 -CheckBlankWriting -DismissOnly` with the authorized blank composer and process ID. This exercises the dot, design starter, preview and focus recovery. Add `-PointerDot` to exercise a mouse click and verify that the dot returns after dismissal in the still-empty field. Keep the pointer clear during this run. In a disposable offline TypeOn profile, add `-ResumeConnections` to check the Connections detour instead of dismissal. The test leaves the synthetic draft open in TypeOn for inspection. It requires the original brief and preview, a visible Copy button, no available insertion action and an unchanged blank composer. A separate paste and Undo run still requires the supported clipboard state described below.

To verify repeated T3 edits, start the tested build with a fresh `--focus-trace` file, then use `-CheckBlankWriting -WritingCycles 100 -WritingTrace <same-file>` on the authorized empty composer. Use an empty clipboard. Click inside the blank composer and wait for the dot before starting. UI Automation can report keyboard focus while the provider is still unavailable. Keep the same composer focused. The probe checks each unique unsent sample, waits for a confirmed edit before Undo, and stops if the active editor, content or clipboard changes. It never presses Enter.

Run `Measure-WritingLatency.ps1 -Trace <focus.tsv>` against one completed synthetic test at a time. It pairs timestamps by revision and field and reports the first sample separately from the remaining nearest-rank p95 and maximum. Compare the sample count to the expected number of cycles.

- CaptureToDot begins at the focus monitor’s verified capture. NotificationToHide begins when the monitor invalidates the field and ends after the window hide call.
- PrepareWriter measures construction of the hidden window when hovering or during capture. A reused window needs no preparation.
- ClickToFrame begins at the external marker’s click handler and includes destination verification. OpenToFrame starts after verification. Both end at the first WinUI Rendered event with a loaded prompt of nonzero size.

Preparation may overlap capture. Do not add the intervals together. Compare pointer hover and direct invocation separately, using a fresh process for each first-open sample. These measurements exclude physical display latency and clipboard operations.

[Synthetic briefs](../../../fixtures/blank-writing.jsonl) cover ten requests per category. Desktop tests check request construction and separation from any previous draft. To assess a live provider separately, review each output against its `expect` field, requested language and format, factual accuracy, relevance and editability. Count a pass only when at most minor editing is needed. Score the original six categories against 54 of 60. Report the ten additional video prompts separately, with no fabricated critical facts or automatic actions. No test here sends the briefs to a live model.

## Native Word ranges and formatting

With Word closed, run `powershell.exe -NoProfile -File apps/windows/qa/Test-WordRevisions.ps1`, then repeat with `-Unicode` to insert an emoji before the repeated word. The packaged checker supplies the ranges. Native Word automation checks the second occurrence, independent formatting, Track Changes on and off and one Undo in an unsaved document. This does not exercise the Office.js task pane.

## Inline corrections and Improve in the test editor

Close other instances of TypeOn and its test editor. Use Windows PowerShell 5.1 on an unlocked desktop. Supply a new output directory and leave the mouse and keyboard untouched during the run.

```powershell
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-InlineReview.ps1 -OutputDirectory ./evidence/build/inline-review
```

This test opens an isolated local profile and restricts field reads to the test editor. It waits for three painted underlines on the same revision and uses their screen locations to open the grammar, spelling and clarity popups. It checks the target window before each pointer action. It exercises both the suggested wording and Accept, then checks **Improve**, **Proofread** and **Shorten** on a selection and the launcher's **Improve writing** action without a selection. It compares each preview and replacement with the expected text, sends one native Undo to the test field after each change and checks that a second draft is unchanged. The test uses no clipboard or connected account.

On a display with space for a second placement, the run moves the card beside the marked text and back, checking editor focus and both fields before accepting. The full run also checks the caret after correcting the second identical misspelling following an emoji, a question and plural agreement at the start of a sentence. Add `-AppPath <path-to-WritingAssistant.exe>` to exercise a self-contained package with the locally built test editor.

For the top-left edge case, run the same command with a fresh output directory and `-CheckCorner`. After the three hover edits it moves only the test editor, waits 650 ms for text events to settle and selects the first line. It checks that the selection arrow appears below the line and clears the action buttons for Improve, Proofread and Shorten. The corner run ends after verifying those replacements and Undo. Run the standard command separately for the remaining checks.

## Live Notepad and WordPad

Run one offline Release instance with the launcher visible, English grammar, spelling and clarity enabled, and automatic navigation after Accept off. Close any TypeOn panels. Use Windows PowerShell 5.1 on an unlocked desktop with a new directory for each run. Leave the mouse and keyboard untouched. The Notepad check targets Windows 11 tabbed Notepad. The WordPad check requires an installed English WordPad.

```powershell
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-WindowsEditorReview.ps1 -Editor Notepad -OutputDirectory ./evidence/build/notepad-review
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-WindowsEditorReview.ps1 -Editor WordPad -OutputDirectory ./evidence/build/wordpad-review
```

To test a packaged build, close TypeOn first and add `-AppPath "path/to/WritingAssistant.exe"` to either command. The probe starts the package with fresh preferences after validating the sample and stops its own process before closing the sample. It excludes other running application names at startup. Keep the sample tab selected throughout the run because the exclusions apply to apps and cannot isolate individual tabs. Use `-CheckDocumentActions` with Notepad to include dismissal recovery, Go to text, Accept all and Undo.

Each run creates a uniquely named three-paragraph sample and checks three hover replacements, Improve, Proofread and Shorten on a selected sentence, and Improve writing on the middle paragraph. The test waits 650 ms before each selection and verifies the selected range before opening the toolbar. It also accepts one correction through the launcher, runs Improve writing on the refreshed text and reverses the two edits independently. It checks the complete text, editor focus, launcher count and native Undo. WordPad also checks font, size, emphasis, color and the copy-only fallback for a word containing two styles. The script uses no clipboard. It targets the restored sample tab or WordPad document for cleanup. A failed check can leave the sample open.

## Desktop Word handoff

With desktop Word closed and the Release build available, run this in a fresh PowerShell 7 process on .NET 10 on an unlocked desktop.

```powershell
pwsh.exe -NoProfile -NonInteractive -STA -File apps/windows/qa/Test-WordDelegation.ps1
```

The check opens one unsaved sample in installed Word and runs the Release focus monitor with access restricted to Word. It checks that both a selection and a caret produce the delegated state with zero desktop field reads. It then applies read-only protection to that sample and repeats the selection check. It closes only the unchanged synthetic sample. The Office.js pane needs separate host testing.

## Live T3 Code composer

This optional interactive Windows PowerShell 5.1 check types a short, unsent sample into a real T3 Code composer. Use a blank test conversation, an empty clipboard, and a single offline TypeOn Release instance from this checkout. Enable English spelling, grammar and clarity checking and leave Improve visible in the selection toolbar. Identify the T3 Code window's process ID in Task Manager and substitute it for `1234`.

```powershell
powershell.exe -NoProfile -NonInteractive -File apps/windows/qa/Test-T3Composer.ps1 -ComposerProcessId 1234 -WaitForFocus
```

To test a trusted local package, run it instead of the developer build and pass its exact executable path with `-AppPath`. The test uses the accessibility library beside that executable and verifies the running process path.

Focus the empty composer during the eight-second countdown. Leave the mouse and keyboard untouched until the test finishes. The script checks the process, focused Chromium editor and empty field before typing. It hovers over four marked spans and applies each change separately. It waits for the four suggestions to return after Undo and allows 650 ms before each selection. It checks Improve, Proofread and Shorten on the last two sentences and Improve on the whole paragraph. It verifies a single Ctrl+Z after each change. It checks the help text for local processing before clicking a selection action and uses **Preview local fixes** for the paragraph. It sends no Enter key.

Both inline tests check that the floating launcher returns with the original suggestion count after the paragraph edit and Undo. Start with the launcher visible and the Writing tools panel closed.

For a repeatable clipboard recovery test, use `-TestClipboardRestore` with an empty clipboard. The script checks for an empty clipboard under the write lock, seeds unique multiline Unicode text and exercises the text preservation path on every paste. It checks the seed before returning the clipboard to empty. This is a QA feature. The normal Copy and replace command still copies the replacement.

Add `-CheckMoveAside` to move the spelling popup beside the marked text before applying its suggestion. Use a display with room for the popup on either side. Add `-WrappedDraft` to check repeated words across visual lines. The test verifies that the second “try” is below the first and that only the incorrect occurrence changes. If both fit on the same line, use a narrower composer for this scenario.

The T3 Code paste route writes each correction to the clipboard. The default test stops before typing if any clipboard format is present. Do not clear the clipboard in a wrapper. To test with disposable plain text already copied, add `-PreserveTextClipboard`. This keeps supported text formats in memory and restores their bytes after each verified test paste. It rejects unsupported formats, including OLE bookkeeping entries, before typing. A changed clipboard or a failed edit stops the test. The script removes only an exact sample from the original focused composer. A process interruption can leave the sample or clipboard changed, so save anything important separately.

Run the snapshot tests without accessing the Windows clipboard using the in-memory fixture below. It exercises the empty default, repeated Unicode recovery, concurrent changes and unsupported metadata.

```powershell
powershell.exe -NoProfile -File apps/windows/qa/Test-ClipboardProbe.ps1 -OutputDirectory ./evidence/build/clipboard-probe
```

## Keyboard review in the test editor

Close other instances of TypeOn. Run these checks one at a time on an unlocked desktop with the test editor in front. The launcher test moves the pointer and both tests send keystrokes. The fixture checks the expected foreground window before each input. Give each run a new output directory. Add `-AppPath "path/to/WritingAssistant.exe"` to exercise a self-contained package.

```powershell
pwsh -File ./apps/windows/qa/Test-ReviewKeyboard.ps1 -OpenWith Launcher -OutputDirectory ./evidence/build/launcher-keys
pwsh -File ./apps/windows/qa/Test-ReviewKeyboard.ps1 -OpenWith Shortcut -OutputDirectory ./evidence/build/shortcut-keys
```

The tests exercise the floating launcher and Ctrl+Shift+F7 separately. They navigate to the spelling suggestion and its alternatives, dismiss with Escape, reopen review, accept the grammar correction and use native Undo. The launcher check also samples the wording in both rows before and after moving the selection. Both must show text and change their selected style. The launcher refreshes the remaining suggestions after acceptance. The fixture dismisses that refreshed list before Undo. It checks the exact text in both fields and the focus trace. Spoken announcements need a separate screen reader check.

With NVDA or JAWS running, add `-ExpectedReader NVDA` or `-ExpectedReader JAWS` to either keyboard command. The test requires exactly one confirmation from the named reader after focus returns. For the launcher it must follow the refreshed issue list and precede Escape. TypeOn tries NVDA first, so run JAWS alone when checking that path. The reported interval measures controller acceptance after focus. Audible wording and interruptions require listening separately.

Use `-RequireSpokenConfirmation` for a reader-independent check. Older traces without a reader name still work in this mode. They cannot establish which reader accepted the message.

To recheck a saved trace on the same PC, run `./apps/windows/qa/Test-ReviewConfirmation.ps1 -Trace ./evidence/build/launcher-keys/focus.tsv -OpenWith Launcher`. For traces from another PC, supply its performance counter frequency in ticks per second with `-Frequency`.

## Theme persistence

Run these checks separately in a desktop session with the Release build available. The first test holds the disposable profile's theme file open to deny replacement. It checks the warning, the restored Light theme and the unchanged file. The second uses an isolated build that delays the write until after a Quit request. It verifies immediate Dark theme feedback, navigation while saving and a successful flush before exit. Use a new fixture directory each time and keep this build out of releases.

```powershell
$app = 'apps/windows/WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe'
powershell.exe -NoProfile -File apps/windows/qa/Test-ThemePersistence.ps1 -AppPath $app
$slow = './evidence/build/slow-theme'
./apps/windows/qa/Build-IsolatedWinUIFixture.ps1 -Scenario SlowTheme -OutputDirectory $slow
powershell.exe -NoProfile -File apps/windows/qa/Test-ThemePersistence.ps1 -AppPath "$slow/bin/WritingAssistant.exe" -SlowTheme
```

## Idle resource checks

Close other TypeOn instances and leave the synthetic editor focused and untouched for the full run. Each command uses an isolated profile and a new output directory. The default measurement window is five minutes after warm-up. Use `-Seconds` for a shorter smoke test.

```powershell
pwsh -File ./apps/windows/qa/Measure-Idle.ps1 -OutputDirectory ./evidence/build/idle-on
pwsh -File ./apps/windows/qa/Measure-Idle.ps1 -Paused -OutputDirectory ./evidence/build/idle-paused
pwsh -File ./apps/windows/qa/Measure-Idle.ps1 -ExcludeEditor -OutputDirectory ./evidence/build/idle-excluded
pwsh -File ./apps/windows/qa/Measure-Idle.ps1 -PassiveMemory -Seconds 420 -OutputDirectory ./evidence/build/idle-passive
pwsh -File ./apps/windows/qa/Measure-Idle.ps1 -ManagedMemory -Seconds 72 -OutputDirectory ./evidence/build/idle-managed
```

Each run records CPU time, working set, private memory, handles, threads, GDI objects and USER objects every 15 seconds in `resources.csv`. The summary identifies the app and editor assemblies by SHA-256. Use `-AppPath` and `-EditorPath` to measure published executables instead of the default Release outputs. The excluded-editor case keeps checking enabled and verifies that the saved exclusion blocked reads of the foreground fixture.

For an enabled editor, `UnderlineGaps` reports how often TypeOn hid and repainted the mark during measurement, the total time hidden and the longest interruption in milliseconds. The timestamps come from the app's trace. A final missing repaint fails the run. Paused and excluded editors should have no underline events.

Use `-PassiveMemory` to sample cumulative managed allocations, memory estimates and collection counts every 30 seconds without requesting garbage collection. Use `-ManagedMemory` for a separate retention test with forced collections. Both require PowerShell on .NET 10. The passive estimate includes uncollected objects. The allocation rate includes the diagnostic itself. Measure normal timing without either switch.

The managed probe also reports committed managed heap bytes and the thread count at each checkpoint. Committed space includes memory available for reuse. Live managed bytes alone cannot explain changes in process private memory.

For a longer interval between collections, use `-CollectAtEnd -Seconds 165` instead of `-ManagedMemory`. It requests one baseline collection ten seconds after launch and another 150 seconds later. Compare `PrivateBefore` and `PrivateAfter` in bytes with the process samples in `resources.csv`. These values include native memory. A decrease after collection alone does not identify the owner of the allocations.

Use `-ManagedMemory` in PowerShell running on .NET 10 for a separate retention check. The script compiles a local startup hook into the test output folder and passes it only to the disposable TypeOn process. It forces collections beginning ten seconds after startup and records `managed.csv` at 30-second intervals. Compare changes in cumulative allocated bytes over the same time interval, and inspect live bytes after collection separately. These samples exclude native WinUI resources. Forced collections affect CPU and working set, so use the regular run for performance measurements.

The script checks the foreground window once per second and records the assistant process's CPU time as a percentage of one core. It reports working set before and after the interval and the lifetime peak, including startup. An active run must paint the first underline before measurement. A paused run must show disabled checking with zero field read attempts. The trace counts paragraph read attempts separately from geometry updates. It does not measure power or system wakeups.

Use results for an idle comparison only when `Uninterrupted` is true. The probe compares the Windows last-input timestamp at both ends of the interval. It records no key, pointer or timestamp data in the report. An interrupted run keeps its CPU, memory and `ReadsDuringMeasurement` totals and leaves `IdleReads` empty.

## Timing checks

Build the Release x64 solution and the Word checker from the repository root. With the dependencies cached, use `./Build-TypeOn.cmd --offline` and `pwsh -File ./apps/word/build.ps1 -Offline` for the first two commands.

```powershell
dotnet build .\apps\windows\TypeOn.slnx -c Release
.\apps\word\build.ps1
.\apps\windows\qa\Build-DesktopProbe.ps1
```

The optional probe builder looks for Visual Studio, then for the per-user compiler and libraries described in the root launcher setup. The per-user installation also needs the matching Microsoft VC CRT headers under `vc/include` and Windows SDK C++ headers under `sdk/c/Include/<version>`. Without the probe DLL the fixture uses GDI and cannot measure frame pacing.

Close other TypeOn instances and keep the synthetic editor in the foreground during each run. Use a new output directory for each run and the same power setting, display, DPI and desktop theme when comparing results. Use an app build that supports `--qa-test-editor-only`. The scripts pass this flag to limit field lookup to WritingAssistant.TestEditor and check traced read attempts against the process ID they launched.

```powershell
.\apps\windows\qa\Measure-Typing.ps1 -OutputDirectory .\docs\desktop-build-plan\.workflow\typing-run
.\apps\windows\qa\Measure-Review.ps1 -OutputDirectory .\docs\desktop-build-plan\.workflow\review-run
```

The typing run alternates checking off, on, on and off on the same native field. The editor timestamps synthetic input, receipt of the character and the new glyph pixels. With the desktop probe built, capture uses DXGI's desktop presentation timestamps. Check counts of coalesced frames before using the first-match times. The fallback records GDI observation intervals. The assistant trace records the engine and underline paint using the same performance counter. Each paint is matched to a read of the same revision after the host received the key. The 95th percentile uses the full sample count and is null when too few events were observed to determine it. [Desktop frame timestamps](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)

For a second comparison, add `-SweepInputPhase` to the typing command with a fresh output directory. This requires the DXGI probe. Each 36-key run covers twelve evenly spaced positions within the display refresh cycle three times in the same interleaved order. Timing still starts when the key is sent. The output records the requested slot, actual fraction of a refresh since vertical blank and absolute scheduling error. Compare both modes' scheduling errors and keep the ordinary and controlled runs separate. The refresh interval and the other work running on the desktop can affect both.

Use `-TypingBursts` to replace the selection with six consecutive characters at a time. Each burst starts with a selection and continues with five insertions. The editor aims for 80 ms between keys and waits for the preceding glyph measurement to finish. Check `NextKeyMs` for actual spacing. The fixture samples each character at its own screen position and checks the entire field after each edit. Only the 12 pauses per mode count toward underline timing. A missing mark in a burst run leaves the 95th percentile unavailable. You can combine this switch with `-SweepInputPhase`, which also waits for the requested point in the display refresh cycle.

With tracing enabled, `review-timing.csv` lists elapsed milliseconds from each click to launcher opening, review preparation, show completion, list focus and the first readable desktop frame. These are cumulative milestones. Focus may occur after a readable frame. Blank cells mean no matching event was recorded for that click. Use `./apps/windows/qa/Get-ReviewTiming.ps1 -OutputDirectory <run-folder>` to inspect an existing capture. The desktop frame timestamps remain the source for the latency target.

The review run uses the floating launcher in its isolated profile. It clicks the launcher and presses Escape while a separate multi-worker proofreading workload runs. It samples the wording in the first selected list row, compares it with a warm reference, and waits for focus to return to the actual editor field. The first-readable measure requires at least 90% of the reference glyph edges to retain a 4.5:1 luminance ratio. An exact match is recorded separately when the sampler sees it. Pass a verified PresentMon console executable to `-PresentMon` for an additional graphics trace. Live ETW access depends on the Windows user's permissions. [Intel PresentMon console options](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

The optional DXGI probe also measures a 150-position translation of the real card after the click trials. A high-resolution timer uses DWM's vertical blank timestamp and refresh period to request one physical pixel of movement per refresh. The fixture identifies each visible position from the suggestion's glyphs and saves both submission and presentation timestamps. Compare presentation gaps against the measured display interval, check that the load spans the sweep, and account for unobserved positions and coalesced captures. [DWM refresh timing](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ns-dwmapi-dwm_timing_info) · [Desktop frame timestamps](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)

Pass `-WithoutAppTrace` to measure the same work with TypeOn's diagnostic file writing disabled, as in a normal launch. The external fixture still records the frame timestamps and checks editor focus after every dismissal.

Pass `-AppPath` to use a published or installed candidate for either timing run. `-ExcludedApps` adds executable names to the fixture session’s exclusions.
Pass `-WaitForFixtureFocus` if the desktop needs time to bring the synthetic editor to the foreground. Measurements start after the editor has focus.

## Draft review and sign-in

Run `./apps/windows/qa/Test-DraftReview.ps1 -AppPath <path-to-WritingAssistant.exe> -Theme Light` and repeat with Dark in a Windows test session. The script uses a fresh profile, verifies names and keyboard focus, and tests draft dismissal, bulk acceptance, undo, redo and live checks. After both sample suggestions are dismissed, **Undo last dismissal** should focus the grammar correction and leave the spelling correction hidden. Dismiss the grammar correction again and **Restore all** should bring back both cards. The invalid account inputs should stay local and focus the field that needs correction. This test does not exercise a real credential vault connection.

The desktop sync integration is separate. After building the Release service, run `pwsh -File ./services/preferences-sync/Test-Sync.ps1 -DataDirectory <new-directory> -DesktopDirectory <desktop-output-directory>` with a PowerShell runtime supporting .NET 10. The desktop directory must contain TypeOn.Preferences.dll and WritingAssistant.Engine.dll. This test uses a local service and temporary keys.

## Launcher recovery and display changes

Use the full inline review check with `-CheckDisplayDrag` on an unlocked desktop. The test moves the pointer and drags the disposable launcher to the right edge of each additional screen, then back to the original screen. Leave the mouse and keyboard idle. Use a fresh output directory.

```powershell
powershell.exe -NoProfile -File apps/windows/qa/Test-InlineReview.ps1 -CheckDisplayDrag -OutputDirectory ./evidence/build/display-drag
```

The check compares the launcher DPI with the destination monitor, checks its size and work area, and verifies the grabbed row stays within one pixel of the pointer while the editor keeps focus. A single screen or matching scale factors produce an explicit skip for the mixed-DPI transition. A successful same-scale run still checks placement and the editor workflow. Physical display disconnection and changes to the taskbar remain separate tests.

Use an isolated profile. With TypeOn running, launch it again with the same preferences directory. Confirm that it raises the current workspace and leaves any unsaved draft intact. A second profile must not change the first profile's foreground page.

Verify keyboard review while the notification area is unavailable. Once the shell is ready, check that a single tray icon appears, its menu and keyboard activation work, and the status no longer says it is unavailable. Check exit with a retry pending. Registration retries stop after six delays unless Windows broadcasts a new taskbar.

Test the floating control at 100%, 125%, 150%, 175%, 200%, 250% and 300%. Move it to the bottom of a secondary screen, change the work area, then disconnect that screen. Repeat with the compact and expanded launcher open. Check that the title, close button, keyboard focus and review actions remain reachable.

## Word native revisions

Close Word and run `./apps/windows/qa/Test-WordRevisions.ps1` after building the Word package. The script checks the packaged engine's offsets against two matching words in an unsaved Word document. It applies the second suggestion through the native Word range API with change tracking off and on, checks the recorded changes and verifies that one Undo restores text and formatting. It does not load Office.js or install a certificate.

## Protected Word pane

With the local Word development server and TypeOn sideload registration active, use only the fresh blank document generated by Microsoft's sideload tool. The helper copies its package parts. Never use a personal document.

```powershell
$template = "$env:TEMP\Word add-in 32150785-6b40-45ab-b242-46b5ce87745d.docx"
./apps/windows/qa/New-ProtectedWordFixture.ps1 -Template $template -OutputPath "$env:TEMP\TypeOn-Protected.docx"
```

Open the new file in desktop Word. Confirm read-only protection, then choose Review at cursor. Check for grammar, spelling and clarity suggestions. On WordApiDesktop 1.4 hosts, check that Accept and Apply are disabled while Go to text works. Older hosts may allow Accept. Verify that a rejected insertion displays guidance about editing restrictions, clears the stale review and leaves the sample unchanged. Close without saving and remove the temporary files, registration and test certificate.

### Video prompt popover

Run Test-WriteWithTypeOn.ps1 with -VideoFlow and a fresh -OutputDirectory against the normal Release binary for the disconnected example. Repeat with -VideoFlow -SimulatedProvider and -AppPath pointing to the isolated Writing fixture to exercise streamed text, Stop availability and blocked insertion while the preview is incomplete. Both runs use a disposable native editor, select Video prompt in More, and click outside to verify unchanged text. Do not use the simulated binary as the normal app. On a real Flow page, separately verify automatic context selection, keyboard focus, scroll, placement and dismissal without sharing page contents.

### Desktop browser writer

Use Node with the installed Playwright Core package, a current Windows Release build and no other TypeOn process. Run `node apps/qa/verify-desktop-writer.mjs` for installed Edge or set `TYPEON_BROWSER=chrome` for Chrome. The browser runs in a disposable profile with intercepted synthetic pages. The probe checks the blue marker, focused writer, automatic video, ordinary and email starters, offline preview and dismissal. It checks that the original editor and neighboring input stayed unchanged. No clipboard, sign-in or external writing request is needed. Keep the window in front while it runs.

For manual verification with a real Flow page, start one normal TypeOn instance and use `Test-LiveWritingDot.ps1 -Editor chrome -ExpectFlow -TimeoutSeconds 100` (or msedge). Focus the empty prompt and wait for the painted marker before clicking. Do not choose either suggestion. Wait for the prompt and both label checks. The probe inspects only the TypeOn UI. If it starts after the dot was clicked, writer and chip checks can still pass independently of the marker check.

For video testing with the disposable native editor, add one of these switches to `-VideoFlow` per run. Keep each output directory separate.

- `-InsertVideo` checks exact insertion, focus return and one Undo without using the clipboard.
- `-HeldClick` uses an 85 ms outside press. The default sends down and up together to exercise fast dismissal.
- `-SwitchAway` changes focus with the pointer outside and checks that the preview survives.

The browser test now checks the reference starter, replacing only the selected placeholder, returning to starters before an edit, keeping edited work safe, and Escape from the offline example. Set `TYPEON_VERIFY_RESUME=1` to run the separate Create Video case that navigates to Connections and resumes the reference in copy-only mode. Clear that environment variable for the full five-page suite.

The Flow browser checks sample focus and hit testing across the prompt for at least five seconds. Use one optional environment flag at a time with `node apps/qa/verify-desktop-writer.mjs`, then clear it before switching modes.

- `TYPEON_VERIFY_LOCALES=1` replays the video labels in [flow-labels.json](../../../fixtures/flow-labels.json) on disposable pages, including right-to-left Arabic. It also checks a French homepage field and a Spanish search field. The English variant with “that” was observed in Edge. The other entries were observed in Chrome. Recheck the hosted wording if Flow changes.
- `TYPEON_VERIFY_OUTSIDE=1` clicks back into the synthetic editor and checks dismissal, focus and unchanged fields.
- `TYPEON_VERIFY_PASTE=1` is an opt-in clipboard test. Use only with an empty clipboard and avoid copying anything while it runs. It invokes Paste in the isolated app, checks the exact unique sample before removing it, then verifies the browser contents, neighboring field and one Ctrl+Z. If interrupted after paste, the clipboard may still contain the synthetic sample. The ordinary suite never invokes Paste.

Run `Test-WriteWithTypeOn.ps1 -VideoFlow -VideoReference -SimulatedProvider` with a fresh `-OutputDirectory` and `-AppPath` pointing to the isolated Writing fixture. It checks incomplete and cleared references, a completed synthetic brief, a revision of the edited preview and Previous. No insertion or account is needed.

Run `Test-WriteWithTypeOn.ps1 -VideoFlow -VideoIdeas -SimulatedProvider` with the same isolated Writing build and a fresh output directory. The fixture returns a copy of the built-in video chip and a three-field scene template. Choosing the copy must open an editable brief. Removing any scene detail must block Ctrl+Enter. Completing all three must enable Draft. The only request in the trace should be the original ideas request, and the destination should stay empty.

Run `Test-WriteWithTypeOn.ps1 -VideoFlow -VideoEscape -SimulatedProvider` with a freshly built Writing fixture supplied via `-AppPath` and a new `-OutputDirectory`. Enter starts generation from the first chip. Stop must receive focus automatically. Escape must return to the original brief and acknowledge cancellation. Editing the brief clears the acknowledgement. The fixture sends a late reply and records its delivery so the test can verify that the preview and destination stay empty.

### Compact browser and recovery checks

For compact light-theme opening checks, set TYPEON_VERIFY_THEME=Light, TYPEON_VERIFY_COMPACT=1 and TYPEON_VERIFY_FRAMES=1. The probe checks the first three sampled light headers for visible ink and square outer corners. It also fills the local preview with a long sample and compares the card, Close and Paste bounds against the browser document. It leaves the page untouched. This does not detect unrelated overlays on top of a browser.

Set TYPEON_QA_SLOW_FIRST=1 for the isolated Writing build with -SimulatedProvider -VideoFlow -VideoReference to delay the first synthetic response by 4.8 seconds and check waiting feedback. The flag is only read by the disposable service and QA script.

For scroll recovery, run the disposable desktop browser check with TYPEON_VERIFY_COMPACT=1, TYPEON_VERIFY_FRAMES=1 and TYPEON_VERIFY_SCROLL=1. The synthetic page intercepts F8 to move its focused editor down, up, fully off screen and back. The check compares actual scroll offsets with marker movement and requires the pencil to disappear off screen. Add TYPEON_VERIFY_RTL=1 for a right-to-left field, TYPEON_VERIFY_RESIZE=1 for a subsequent window resize and TYPEON_VERIFY_REOPEN=1 for six pointer cycles with caret alignment checks. Leave paste disabled.

For verify-desktop-writer.mjs, set TYPEON_BROWSER to chrome or msedge. TYPEON_VERIFY_COMPACT=1 requests a 1024 by 576 window, scrolls the page and adds a synthetic upload button. TYPEON_VERIFY_RESIZE=1 centers the Create Video editor and shrinks the disposable window after the dot becomes interactive. It checks that the pencil tracks the field. Combine COMPACT and RESIZE with TYPEON_VERIFY_FRAMES=1 to exercise a padded editor moving 75 physical pixels while the previous caret location remains inside the field. This catches stale Chromium caret coordinates that a simple bounds check would accept. Combine with TYPEON_VERIFY_OUTSIDE=1 to test a click inside the field. Separately use TYPEON_VERIFY_SOURCE_LOSS=1 to return focus to the host and remove its field on Escape. Non-paste checks compare the Windows clipboard sequence without reading its contents. Do not copy during the check.

Build-IsolatedWinUIFixture.ps1 -Scenario Writing -CompactWriter constrains the test work area to 1024 by 576 physical pixels. Use the VideoReference, InsertVideo and VideoEscape cases separately. Test-InlineReview.ps1 -CheckSourceLanguage with the isolated selection fixture checks the short park sentence, English source choice, explicit retry and both untouched editors.

### Composer clipboard regression tests

Run dotnet run --project apps/windows/qa/PasteProbe -c Release on Windows. This standalone probe links the production backup, text verification and dispatch confirmation logic with an in-memory clipboard and uses real Windows global memory and OleDuplicateData. It does not link the system clipboard adapter or send keystrokes. Synthetic transactions check restoration of six formats, a newer copy, contention, failed and partial dispatch, the wrong occurrence, timeout and an unavailable editor. A separate check changes the sequence while retaining identical text. This does not verify WinRT publication or real Ctrl+V. Test-ClipboardProbe.ps1 separately checks the QA snapshot and cleanup logic.

The probe registers HTML Format and Rich Text Format with Windows and resolves their names through production code. It checks byte preservation, format order, transient restore rejection, lookup failure, unavailable data and newer copies. Supported nonempty snapshots require Unicode text and can include ANSI, OEM, locale, HTML and RTF, up to 1 MiB per format. Arbitrary application formats and images remain outside this backup path. The clipboard data and ownership calls are simulated. This probe does not perform a real paste.

TYPEON_VERIFY_TYPING=1 in verify-desktop-writer.mjs types one letter in a disposable Create Video editor and clears it with Backspace. The marker must disappear and return. Combine with TYPEON_VERIFY_COMPACT=1 and TYPEON_VERIFY_RESIZE=1 to check scrolled placement and center tracking during hover. No paste is performed. The separate opt-in paste test requires an empty clipboard and now fails if the harness has to clean up the test phrase itself.

### Flow opening position and paint

Set TYPEON_VERIFY_COMPACT=1 and TYPEON_VERIFY_FRAMES=1 when running verify-desktop-writer.mjs to check a scrolled synthetic Create Video field and a neighboring upload button. Repeat with TYPEON_VERIFY_FRAMES=bottom to maximize the disposable window and require placement above a low field. Run each case in Chrome and Edge. The local page has a blue background to distinguish an unpainted transparent surface from a white frame.

For 1.15 seconds after clicking, the probe samples only a padding point owned by the foreground fixture writer and checks its vertical bounds against the field. It rejects a bright sample, inadequate dark samples, a side change or any vertical overlap in these layouts. The page separately checks that the upload button received no pointer entry, focus or click. Sampling is not a continuous recording and cannot rule out every transient frame. These cases do not use paste or a live provider.

### Writer origin and desktop lifetime

Use Test-LiveWritingDot.ps1 -Editor msedge -ExpectFlow -RequirePencil -TimeoutSeconds 120 to distinguish an external pencil session from the drafting shortcut. The probe can attach to an already open marker session. Only a separate painted-dot PASS establishes that the marker was sampled before activation. The writer check tests focus and hit testing at three prompt positions and both Flow starters. Ask the tester to check placement against the actual reference tile. The probe does not inspect the page. The compact frame suite on disposable pages includes the alternate English label, a reference tile and separate upload control.

Run-TypeOn.cmd -- --lifetime-log=evidence/build/my-session.tsv enables a per-launch diagnostic. Choose a new filename in an existing directory. An existing file is left alone and a repeat launch activates the current instance without changing its logging. This log records timestamps and fixed lifecycle events only. It is separate from the more detailed synthetic focus trace. For a normal Settings or tray Quit, expect Starting, Ready, Quit, Closed and DispatcherReturned. A WindowClose event indicates a close without explicit Quit. A log ending at Ready may mean the app is still running or was interrupted. Check the process and Windows event logs before attributing a cause.

Test-DesktopLifetime.ps1 -AppPath <Release executable> -OutputDirectory <new folder> exercises a normal quit, interruption of a disposable draft-only process and refusal to overwrite a pre-existing file. It checks every recorded line for unexpected payloads. It never ends the normal tray app.

### Repeated Flow pencil opening

Run apps/qa/verify-desktop-writer.mjs with TYPEON_BROWSER=msedge or chrome, TYPEON_VERIFY_COMPACT=1, TYPEON_VERIFY_FRAMES=1 and TYPEON_VERIFY_REOPEN=1. This uses the intercepted Create Video page, waits 1.2 seconds on hover, clicks the pencil, checks the focused marker session and both starters, then clicks X. All six cycles use the same browser field and desktop instance. This mode does not enter text, run generation or paste. It checks the page markup, neighbor, clipboard sequence, exactly six opens and no loss of the original destination. The frames flag supplies the hosted label and reference tile in this mode. Run without REOPEN to measure opening frames separately.

For the complementary stale-target check, remove TYPEON_VERIFY_REOPEN and use TYPEON_VERIFY_SOURCE_LOSS=1. Escape in the synthetic browser removes the field and must dismiss the empty writer. An Unavailable notification from the original browser during writer activation may be followed by DraftFocusHandoff and SelfOwned. Protected fields, changed text and lost targets must not be accepted by that opening exception.

### Pencil release and outside-click controls

The six REOPEN cycles now use a quick press, holds of 85, 220, 450 and 850 ms and another quick press. The synthetic page listens for pointerdown, mousedown, pointerup, mouseup, click and dblclick in capture phase, starting after the fixture has received focus. No event may reach the page during pencil or X clicks. For the positive control, replace TYPEON_VERIFY_REOPEN=1 with TYPEON_VERIFY_OUTSIDE=1. One deliberate click in the test editor must produce one complete click sequence and dismiss the preview. Do not set both modes together.

Check focus.tsv for DraftOutsidePress (pressed during deactivation), DraftOutsideCapture (editor capture paired with deactivation), DraftReturnedToEditor (empty browser writer lost focus), DraftActivationDenied (foreground activation failed), or DraftEmptySourceLost (destination invalidated). A blank panel disappearing by itself does not establish which occurred.

### Browser alternative selection without paste

After a Release build, quit the normal tray app and run `node apps/qa/verify-browser-range.mjs` with TYPEON_BROWSER set to msedge or chrome. Repeat with TYPEON_RANGE_EMOJI=1 for a non-BMP prefix. The script renders a synthetic intercepted page. Test-BrowserRange.ps1 builds a separate focus assembly without the composer paste path. The test verifies two underlines and the exact second selection before dispatch, including unchanged text and clipboard sequence. It cannot verify insertion or Undo.

Set TYPEON_RANGE_SIMULATE=1 to exercise confirmation after a delayed browser edit. The fixture signals a verified range in place of sending Ctrl+V. After 180 ms Playwright checks the focused element and exact second occurrence, then inserts text directly into the disposable editor. The test requires one dispatch, one applied event, an exact text match, only the first underline remaining, an unchanged neighboring field and one browser Undo restoring the original. The clipboard sequence must stay unchanged during the desktop probe. This mode does not test Windows paste, clipboard backup or restoration, or a signed-in website.

Set TYPEON_RANGE_SLOW_ACK=1 to simulate a cached caret for 750 ms before the fixture reads the real browser selection. This is independent of TYPEON_RANGE_DELAY_MS, which delays the subsequent browser edit in simulation mode (default 180 ms). Delays at or beyond the one-second confirmation budget are expected to time out.

The probe fails if clipboard sequence numbers differ. Two zero readings mean that Windows did not provide a usable sequence. The probe reports that check as inconclusive even if the selection and Undo tests pass. Production clipboard protection still refuses a zero sequence.

The disposable focus assembly supplies a stable synthetic sequence for normal range tests. Set TYPEON_RANGE_BLOCK to zero or changed to simulate an unavailable sequence or a new copy before selection. Both cases require a visible refusal, no dispatch, and the original browser caret and field contents. These modes take precedence over TYPEON_RANGE_SIMULATE. The separate desktop sequence check only observes metadata and cannot prove that restoration works.

Blocked runs check that Copy instead is available and warns about replacing clipboard contents. By default the probe never invokes Copy. For a retry test, build the InlineCopy scenario with Build-IsolatedWinUIFixture.ps1 and set TYPEON_RANGE_COPY_FIXTURE to its absolute bin directory. The probe verifies the fixture marker in the copied desktop assembly before launching. This fixture replaces WritingClipboard with a local file counter that accepts only the chosen alternative “beautifully” marked private, fails the first attempt and succeeds on retry. Keep the normal tray app closed during these tests.

### Ask, Translate and Rephrase in disposable browser editors

Build the CustomSelection fixture with Build-IsolatedWinUIFixture.ps1 and close the regular tray app. In a fresh PowerShell session, set TYPEON_RANGE_ASK_FIXTURE to the absolute path of the fixture's bin directory. Set TYPEON_RANGE_POPUP to ask, TYPEON_RANGE_SIMULATE to 1 and TYPEON_RANGE_EMOJI to 1. Run `node apps/qa/verify-browser-range.mjs` once with TYPEON_BROWSER set to msedge and once with chrome.

The synthetic provider accepts only the expected question and selected sentence. The check verifies that Ask returns a copy-only answer, then closes the popup and verifies the exact original range, editor focus, neighboring input and clipboard sequence. The page is intercepted locally. No hosted site, live model or Windows paste is involved.

Repeat with TYPEON_RANGE_ASK_CHANGED set to 1. The test changes the selected quantity after the question is ready and before Send. It requires an explicit stale-selection rejection, zero requests, no answer, and preservation of the edited page. Unset the variable after this scenario.

For Translate, use the same isolated fixture and set TYPEON_RANGE_POPUP to translate. Run each browser separately. The local page is scrollable. The test checks that wheel input moves the open language list, leaves the closed picker unchanged and preserves the exact simulated Korean result when you reopen and scroll the list. It expects one translation request, unchanged text and selection, editor focus and the initial page scroll position. A zero clipboard sequence on both reads is inconclusive. The fixture cannot dispatch a paste.

For Rephrase, set TYPEON_RANGE_POPUP to rephrase and keep the CustomSelection fixture, simulation and emoji settings above. The test chooses the second response, checks the exact browser selection, supplies the expected replacement via direct browser input after TypeOn confirms the range and checks one Undo. Run again with TYPEON_RANGE_BLOCK set to edited to change Friday to Monday at the same offsets before Replace. The stale preview must close or reject the edit without dispatching it. The changed and unconfirmed modes exercise a simulated clipboard sequence change and a missing editor acknowledgement. They must retain the selected alternative and guard repeat edits. Clear TYPEON_RANGE_BLOCK after these cases.

For the native popup use Test-InlineReview.ps1 with -CheckRewriteOptions, -CustomFixture pointing to the CustomSelection executable, a new -OutputDirectory and -Theme Light or Dark. The test exercises a timeout with Show changes enabled, a successful Improve retry, a second Rephrase choice and cancellation with a late reply. Its Copy check requires the isolated in-memory substitute. It then replaces the selection and checks the original text and neighboring field after one Undo.

For the native test editor use Test-InlineReview.ps1 with -CustomFixture pointing to the newly built executable, -CheckTranslationScroll and a new -OutputDirectory. Use -CheckMoreMenu separately for arrow keys, Home, End and two-step Escape. The latter also runs without a simulated provider in the offline desktop kit.

### Friendly and Shorten streaming

Build the isolated CustomSelection fixture and run Test-InlineReview.ps1 with -CustomFixture pointing to its WritingAssistant.exe, -CheckStreamActions, a fresh -OutputDirectory and -Theme Light or Dark. The disposable provider returns partial text and waits 1.8 seconds before completing. The check requires Cancel while streaming, no usable Accept or Copy until completion, an exact edit, one Undo and an unchanged neighboring field. Run Measure-SelectionLatency.ps1 on the resulting focus.tsv to inspect UI timing. The mock transport tests separately exercise request count, model preference, paragraph structure and final validation.

### Selection popup corrections

Run Test-InlineReview.ps1 with -CheckPriorityFixes, a fresh -OutputDirectory and -Theme Light or Dark. The synthetic native editor checks the automatic combined preview, a primary-button click, selected text only, an unchanged neighbor and one Undo. ReviewProbe respects the Windows primary mouse button setting.

For the browser probe above, set TYPEON_RANGE_SIMULATE=1, TYPEON_RANGE_EMOJI=1 and TYPEON_RANGE_POPUP to fixes or improve. Leave TYPEON_RANGE_BLOCK and TYPEON_RANGE_COPY_FIXTURE unset. The first mode accepts the automatic fixes. The second explicitly switches to Improve before choosing Replace. Both require a single request, a verified selected passage, exact replacement and a matching desktop confirmation. The isolated probe substitutes direct browser input for Windows paste. It never verifies system clipboard restoration.

For selection recovery keep TYPEON_RANGE_SIMULATE=1 and use TYPEON_RANGE_POPUP=improve with TYPEON_RANGE_BLOCK=unconfirmed. The fixture reports dispatch and the browser withholds the edit. The popup must retain the exact preview, offer manual Copy, show the clipboard warning and remove replacement. With TYPEON_RANGE_POPUP=fixes and TYPEON_RANGE_BLOCK=zero or changed, the fixture refuses dispatch and retry must remain available. These cases never invoke Copy. Each requires the original range and both fields to stay unchanged.

Set TYPEON_RANGE_DROP_AFTER_CONFIRM=1 with TYPEON_RANGE_SIMULATE=1 and TYPEON_RANGE_POPUP=improve or fixes to simulate a provider that becomes unavailable immediately after the expected text is observed. The probe records any redundant read and requires a single confirmed edit. For compilation only, Test-BrowserRange.ps1 accepts -BuildOnly with the usual browser and unique title. This mode exits before launching the desktop app and does not establish an integrated test result.

### Separate editor and preview timings

Run Measure-SelectionLatency.ps1 with -Trace and -IncludeEditor to add a Stage column and completed editor intervals. Opening measures the trigger to the card-visible event. Automatic measures card-visible to the first local fixes ready event, excluding a later return to cached suggestions. Preview uses the existing request to response measurements. Replacement measures each accept request to its matching outcome. Keep unconfirmed or unavailable outcomes separate from applied edits. Times exclude the delay while the user reviews the preview. These events measure app code, not screen painting. Simulated browser input includes the test harness delay. Run Test-SelectionLatency.ps1 to check pairing, retries, privacy, error handling and compatibility with preview-only output.
