param([Parameter(Mandatory)][string]$AppPath,
    [switch]$CheckReopen,
    [switch]$CheckNavigation,
    [switch]$CheckContrast,
    [switch]$CheckChat,
    [switch]$CheckChatSizes,
    [switch]$CheckRestrictedChat,
    [switch]$CheckGuided,
    [switch]$CheckGuidedLarge,
    [switch]$CheckCorrection,
    [switch]$CheckSharedSnippets,
    [switch]$CheckCopy,
    [switch]$CheckRunningApps,
    [switch]$CheckFilePickers,
    [switch]$CheckWorkspaceRecovery,
    [ValidateSet('System', 'Light', 'Dark')][string]$Theme = 'System')

# Run against a disposable profile. Address only windows owned by the test process.
$ErrorActionPreference = 'Stop'
if ($CheckChatSizes) {
    $CheckChat = $true
    Add-Type 'using System;using System.Runtime.InteropServices;public class ChatLayoutProbe{[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,int flags);}'
}
if ($CheckGuidedLarge) { $CheckGuided = $true }
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
if ($CheckRunningApps -or $CheckFilePickers -or $CheckWorkspaceRecovery -or $CheckContrast) { $CheckNavigation = $true }
if ($CheckCopy -and !$CheckChat -and !$CheckGuided -and !$CheckCorrection) { $CheckNavigation = $true }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$testDir = Join-Path ([IO.Path]::GetTempPath()) ("TypeOn-review-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDir | Out-Null
$profilePath = Join-Path $testDir 'profile'
New-Item -ItemType Directory -Path $profilePath | Out-Null
@{ finished = $false } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'first-use.json') -Encoding ascii
@{ mode = $Theme } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'appearance.json') -Encoding ascii
if ($CheckWorkspaceRecovery) {
    # Simulate an interrupted session with one running job and one paused job.
    $local = Join-Path $profilePath 'workspaces/local'
    New-Item -ItemType Directory -Path $local -Force | Out-Null
    $workspaceFile = Join-Path $local 'workspace.json'
    $jobs = foreach ($state in 1,2) {
        @{ id = [guid]::NewGuid().ToString(); agent = 0; text = "QA checkpoint $state"
           attachmentIds = @(); state = $state; findings = @(); recoveries = 0
           createdAt = [DateTimeOffset]::UtcNow.ToString('o') }
    }
    @{ enabled = $true; attachments = @(); jobs = $jobs } | ConvertTo-Json -Depth 6 |
        Set-Content -LiteralPath $workspaceFile -Encoding ascii
}
$arguments = @('--write', '--qa-review-window', '--qa-draft-only', ('"--preferences-dir=' + $testDir + '\profile"'),
    ('"--exclusions-file=' + $testDir + '\exclusions.json"'))
$app = Start-Process -FilePath (Resolve-Path -LiteralPath $AppPath).Path -WindowStyle Hidden -PassThru -ArgumentList $arguments
try {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    . (Join-Path $PSScriptRoot 'DraftProbe.ps1')
    $desk = Wait-DraftDesk $app

    if ($CheckRestrictedChat) {
        function Assert-PassageToolsHidden {
            foreach ($id in 'ChatAttach','ChatAction_feedback','ChatCopy2') {
                $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
                if ($desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { throw "Unexpected $id." }
            }
        }
        Invoke-ReviewControl OpenChat
        $box = Find-ReviewControl ChatPrompt 'Chat message'
        if ($box.Current.ItemStatus -ne 'Local policy fixture') { throw 'Use the isolated RestrictedChat fixture.' }
        $value = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        Find-ReviewControl ChatAttach | Out-Null
        $value.SetValue('Plain message')
        Invoke-ReviewControl ChatSend
        Find-ReviewControl ChatStatus 'Response 1 ready.' | Out-Null
        Assert-PassageToolsHidden
        $value.SetValue('/summarize')
        Find-ReviewControl ChatStatus 'This account can send messages without attachments.' | Out-Null
        $value.SetValue('Keep this message')
        Invoke-ReviewControl ChatSend
        Find-ReviewControl ChatStatus 'Chat is unavailable for this account.' | Out-Null
        Assert-PassageToolsHidden
        if ($box.Current.IsEnabled) { throw 'Prompt remained enabled after access denial.' }
        Invoke-ReviewControl ChatCheckAccess
        Find-ReviewControl ChatPrompt | Out-Null
        if ($value.Current.Value -cne 'Keep this message') { throw 'Lost prompt during access check.' }
        Invoke-ReviewControl ChatAttach
        Find-ReviewControl ChatStatus 'Passage attached.' | Out-Null
        Invoke-ReviewControl ChatSend
        Find-ReviewControl ChatStatus 'Attachment removed. This account can send messages without attachments.' | Out-Null
        Assert-PassageToolsHidden
        if ($value.Current.Value -cne 'Keep this message') { throw 'Rejected attachment lost the prompt.' }
        Invoke-ReviewControl ChatCheckAccess
        Find-ReviewControl ChatAttach | Out-Null
        Invoke-ReviewControl ChatAttach
        $hint = (Find-ReviewControl ChatStatus).Current.Name
        if ($hint -notmatch '^(To choose a passage|Set Open chat with selection)') { throw "Unexpected recovery hint: $hint" }
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Restricted Chat fixture failed to quit.' }
        Write-Output "Passed $Theme prompt-only access, denial, recheck, attachment revocation and recovery."
        return
    }

    if ($CheckSharedSnippets) {
        Invoke-ReviewControl OpenWritingTools
        Invoke-ReviewControl SnippetTool
        $picker = (Find-ReviewControl SnippetCollection).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $picker.Expand()
        $group = Find-ReviewItemByName 'Local team' 'ComboBoxItem'
        $group.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $picker.Collapse()
        function Get-SnippetDraft {
            (Find-ReviewControl SnippetTemplate).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        }
        function Assert-SnippetBlocked([string]$id) {
            $byId = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
            $control = $desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $byId)
            if (!$control -or $control.Current.IsEnabled) { throw "Expected a disabled $id." }
        }
        Invoke-ReviewControl EditSnippet
        $draft = Get-SnippetDraft
        if ($draft.Current.Value -cne 'Initial text') { throw 'Expected the local shared fixture.' }
        $draft.SetValue('Conflicting text')
        Invoke-ReviewControl SaveSnippet
        Find-ReviewControl SnippetStatus 'This snippet changed' | Out-Null
        Assert-SnippetBlocked SaveSnippet
        if ($draft.Current.Value -cne 'Conflicting text') { throw 'Conflict discarded unsaved work.' }
        if ((Find-ReviewControl LatestSnippet).Current.Name -notlike '*New team text*') { throw 'Missing shared comparison.' }
        $personalKey = (Find-ReviewControl PersonalCopyKeyword).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        if ($personalKey.Current.Value -cne 'hello') { throw 'Missing suggested personal keyword.' }
        $personalKey.SetValue('private-greeting')
        Invoke-ReviewControl SavePersonalCopy
        Find-ReviewControl PersonalCopyStatus 'Saved' | Out-Null
        Assert-SnippetBlocked SaveSnippet
        if ($draft.Current.Value -cne 'Conflicting text' -or
            (Find-ReviewControl SnippetKeyword).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne 'hello') {
            throw 'The personal save changed the shared draft.'
        }
        $draft.SetValue('Revised conflict')
        Invoke-ReviewControl SavePersonalCopy
        Find-ReviewControl PersonalCopyStatus "Keyword 'private-greeting' is already used by 'Greeting'" | Out-Null
        Assert-SnippetBlocked SaveSnippet
        Invoke-ReviewControl MergeSnippet
        if ($draft.Current.Value -cne 'Revised conflict') { throw 'Merge discarded the working draft.' }
        $draft.SetValue('Disconnected')
        Invoke-ReviewControl SaveSnippet
        Find-ReviewControl SnippetStatus 'Cannot reach' | Out-Null
        Assert-SnippetBlocked SaveSnippet
        if ($draft.Current.Value -cne 'Disconnected') { throw 'Outage discarded unsaved work.' }
        (Find-ReviewControl RetrySnippetCollection).SetFocus()
        Invoke-ReviewControl RetrySnippetCollection
        Find-ReviewControl SnippetStatus 'Reconnected.' | Out-Null
        Assert-AccessibleControl SnippetTemplate '' -Focused
        if ($draft.Current.Value -cne 'Disconnected') { throw 'Reconnect replaced the draft.' }
        $draft.SetValue('Published after retry')
        Invoke-ReviewControl SaveSnippet
        Find-ReviewControl SnippetStatus 'Snippet saved.' | Out-Null
        Invoke-ReviewControl EditSnippet
        $draft = Get-SnippetDraft
        if ($draft.Current.Value -cne 'Published after retry') { throw 'Retry did not save to the original group.' }
        if ($Theme -eq 'Dark') {
            $draft.SetValue('Revoke on copy')
            Invoke-ReviewControl SaveSnippet
            Find-ReviewControl SnippetStatus 'This snippet changed' | Out-Null
            Invoke-ReviewControl SavePersonalCopy
        } else {
            $draft.SetValue('Revoke')
            Invoke-ReviewControl SaveSnippet
        }
        Find-ReviewControl SnippetStatus 'You no longer have permission' | Out-Null
        Assert-SnippetBlocked EditSnippet
        Assert-SnippetBlocked NewSnippet
        $files = @(Get-ChildItem -LiteralPath (Join-Path $profilePath 'snippets') -Filter '*.json')
        if ($files.Count -ne 1) { throw 'Expected one personal collection in the disposable profile.' }
        $copies = @(Get-Content -LiteralPath $files[0].FullName -Raw -Encoding utf8 | ConvertFrom-Json | ForEach-Object { $_ })
        if ($copies.Count -ne 1 -or $copies[0].keyword -cne 'private-greeting' -or
            $copies[0].template -cne 'Conflicting text' -or $copies[0].version -ne 0) {
            throw 'Personal copy was missing, overwritten or saved without permission.'
        }
        Write-Output 'PASS personal copy, duplicate protection and permission checks'
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Shared snippet fixture failed to quit.' }
        Write-Output "Passed $Theme snippet conflict, outage, retry, focus, versioned save and permission downgrade."
        return
    }

    if ($CheckCorrection) {
        Invoke-ReviewControl FirstUseSampleButton
        Find-ReviewControl Result '2 suggestions' | Out-Null
        function Assert-HiddenCorrectionControl([string]$id) {
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
            if ($desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { throw "Unexpected $id." }
        }
        $editor = (Find-ReviewControl Sample).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $editor.SetValue('We was ready.')
        Find-ReviewControl PreviewInference 'Local correction fixture' | Out-Null
        Invoke-ReviewControl PreviewInference
        Find-ReviewControl InferenceStatus 'Correction preview' | Out-Null
        if ($CheckCopy) {
            & "$PSScriptRoot/Test-ResponseCopy.ps1" CopyInference InferenceStatus 'We were ready.' 'TypeOn couldn' 'Correction preview copied.'
        }
        $versions = Find-ReviewControl InferenceChoices
        $versions.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $other = Find-ReviewItemByName 'Version 2' 'ComboBoxItem'
        $other.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $versions.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        Find-ReviewControl InferenceStatus 'Correction preview 2 of 2' | Out-Null
        if ($CheckCopy) {
            & "$PSScriptRoot/Test-ResponseCopy.ps1" CopyInference InferenceStatus 'We are ready.' 'TypeOn couldn' 'Correction preview copied.'
        }
        if ($editor.Current.Value -cne 'We was ready.') { throw 'Preview changed the draft.' }
        Invoke-ReviewControl ApplyInferenceButton
        if ($editor.Current.Value -cne 'We are ready.') { throw 'Applied wrong version.' }
        Invoke-ReviewControl UndoDraft
        if ($editor.Current.Value -cne 'We was ready.') { throw 'Expected a single Undo.' }
        $editor.SetValue('Masked example.')
        Invoke-ReviewControl PreviewInference
        Find-ReviewControl CopyInference | Out-Null
        Assert-HiddenCorrectionControl ApplyInferenceButton
        $editor.SetValue('Fresh draft.')
        Start-Sleep -Milliseconds 350
        Assert-HiddenCorrectionControl CopyInference
        Assert-HiddenCorrectionControl ApplyInferenceButton
        Request-SettingsQuit
        Find-ReviewControl SecondaryButton 'Discard changes' | Out-Null
        Invoke-ReviewControl SecondaryButton
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Correction fixture failed to quit.' }
        Write-Output "Passed $Theme version selection, exact acceptance, one Undo, masked output and invalidation."
        return
    }

    if ($CheckGuided) {
        function Assert-NoGuidedResponse {
            foreach ($id in 'GuidedResult','GuidedCopy') {
                $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
                if ($desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { throw "Stale $id is visible." }
            }
        }
        function Assert-GuidedStatusVisible {
            if (!$CheckGuidedLarge) { return }
            Start-Sleep -Milliseconds 450
            $status = Find-ReviewControl GuidedStatus
            $box = $status.Current.BoundingRectangle
            $frame = $guidedPage.Current.BoundingRectangle
            if ($status.Current.IsOffscreen -or $box.Height -le 0 -or
                $box.Top -lt $frame.Top -or $box.Bottom -gt $frame.Bottom) {
                throw "$tool status '$($status.Current.Name)' is outside the page. Status $box, viewport $frame."
            }
        }
        function Test-GuidedFocus([string]$id) {
            if (!$CheckGuidedLarge) { return }
            $control = Find-ReviewControl $id
            $control.SetFocus()
            Start-Sleep -Milliseconds 450
            $bounds = $control.Current.BoundingRectangle
            $frame = $guidedPage.Current.BoundingRectangle
            if (!$control.Current.HasKeyboardFocus -or $control.Current.IsOffscreen -or
                $bounds.Width -le 0 -or $bounds.Height -le 0 -or
                $bounds.Top -lt $frame.Top -or $bounds.Bottom -gt $frame.Bottom) {
                throw "$tool $id is clipped or unfocused. Control $bounds, viewport $frame."
            }
        }
        Invoke-ReviewControl OpenWritingTools
        foreach ($tool in 'RubricTool','LetterTool') {
            Invoke-ReviewControl $tool
            $guidedPage = Find-ReviewControl LocalGuidedFixture
            if ($CheckGuidedLarge -and $guidedPage.Current.ItemStatus -ne 'Large guided labels') {
                throw 'Use the GuidedLarge test build for enlarged text.'
            }
            Assert-AccessibleControl ReturnFromTool 'Back to Writing tools' -Focused
            $sourceLabel,$criteriaLabel,$actionLabel = if ($tool -eq 'RubricTool') {
                'Draft excerpt','Rubric criteria','Request feedback'
            } else {
                'Verified experience and achievements','Role and requirements','Draft cover letter'
            }
            $sourceBox = Find-ReviewControl GuidedSource $sourceLabel
            Assert-AccessibleControl GuidedCriteria $criteriaLabel
            Test-GuidedFocus GuidedSource
            Test-GuidedFocus GuidedCriteria
            $source = $sourceBox.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            $criteria = (Find-ReviewControl GuidedCriteria).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            $criteria.SetValue('First')
            $source.SetValue('Slow')
            $submit = Find-ReviewControl GuidedSubmit $actionLabel
            $submit.SetFocus()
            if ($CheckGuidedLarge) {
                Start-Sleep -Milliseconds 450
                $bounds = $submit.Current.BoundingRectangle
                $viewport = $guidedPage.Current.BoundingRectangle
                if ($submit.Current.IsOffscreen -or !$submit.Current.HasKeyboardFocus -or
                    $bounds.Height -lt 42 -or $bounds.Width -le 0 -or
                    $bounds.Left -lt $viewport.Left -or $bounds.Right -gt $viewport.Right -or
                    $bounds.Top -lt $viewport.Top -or $bounds.Bottom -gt $viewport.Bottom) {
                    throw "Enlarged $tool submit is clipped or unfocused. Button $bounds, viewport $viewport."
                }
                Write-Output "Passed enlarged $tool submit bounds $bounds in $viewport."
            }
            Invoke-ReviewControl GuidedSubmit
            Assert-AccessibleControl GuidedCancel 'Cancel request' -Focused
            Invoke-ReviewControl GuidedCancel
            Find-ReviewControl GuidedStatus 'Request cancelled.' | Out-Null
            Assert-GuidedStatusVisible
            Assert-AccessibleControl GuidedSubmit '' -Focused
            Invoke-ReviewControl GuidedSubmit
            $sourceBox.SetFocus()
            $source.SetValue('Fresh')
            $criteria.SetValue('Second')
            if ($CheckGuidedLarge) { (Find-ReviewControl GuidedSubmit).SetFocus() }
            Invoke-ReviewControl GuidedSubmit
            Find-ReviewControl GuidedStatus 'Response ready.' | Out-Null
            Assert-GuidedStatusVisible
            Start-Sleep -Milliseconds 2200
            $result = (Find-ReviewControl GuidedResult 'Response').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            if (!$result.Current.IsReadOnly -or $result.Current.Value -cne 'Fresh / Second') { throw 'Unexpected guided response.' }
            Assert-AccessibleControl GuidedCopy 'Copy response'
            Test-GuidedFocus GuidedResult
            Test-GuidedFocus GuidedCopy
            if ($CheckCopy) {
                & "$PSScriptRoot/Test-ResponseCopy.ps1" GuidedCopy GuidedStatus 'Fresh / Second' 'TypeOn couldn'
            }
            $criteria.SetValue('Third')
            Assert-NoGuidedResponse
            foreach ($case in 'Timeout','Empty','Revoke') {
                $source.SetValue($case)
                (Find-ReviewControl GuidedSubmit).SetFocus()
                Invoke-ReviewControl GuidedSubmit
                $expected = @{Timeout='The writing service timed out.';Empty='The writing service did not return';Revoke='Access changed.'}
                Find-ReviewControl GuidedStatus $expected[$case] | Out-Null
                Assert-GuidedStatusVisible
                Assert-NoGuidedResponse
                if ($case -ne 'Revoke') { Assert-AccessibleControl GuidedSubmit '' -Focused }
            }
            Invoke-ReviewControl ReturnFromTool
            Assert-AccessibleControl $tool '' -Focused
            Write-Output "Passed $Theme $tool cancellation, stale completion, retry, response invalidation, access loss and focus."
        }
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Guided fixture failed to quit.' }
        return
    }

    if ($CheckChat) {
        Invoke-ReviewControl OpenChat
        $box = Find-ReviewControl ChatPrompt 'Chat message'
        if ($box.Current.ItemStatus -ne 'Local fixture') { throw 'Use the isolated Chat fixture.' }
        $value = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $box.SetFocus()
        if ($CheckChatSizes -and $Theme -ne 'System') {
            . (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
            Add-Type -AssemblyName System.Windows.Forms
            $previousDpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
            try {
                if (![Windows.Forms.SystemInformation]::HighContrast) {
                    $expectedSurface = if ($Theme -eq 'Dark') { 0x2b211b } else { 0xffffff }
                    Wait-InlineResult "$Theme chat composer surface" {
                        $rect = $box.Current.BoundingRectangle
                        $point = New-Object InlineProbe+Point
                        $point.X = $rect.Left + $rect.Width * 0.75
                        $point.Y = $rect.Top + $rect.Height / 2
                        [InlineProbe]::MarkerPainted($app.Id, $point, $expectedSurface)
                    } | Out-Null
                    Write-Output "Passed $Theme chat composer surface."
                }
            } finally { [InlineProbe]::SetThreadDpiAwarenessContext($previousDpi) | Out-Null }
        }
        $value.SetValue('Local test')
        Invoke-ReviewControl ChatSend
        Assert-AccessibleControl ChatCancel 'Cancel response' -Focused
        Invoke-ReviewControl ChatCancel
        Find-ReviewControl ChatStatus 'Response cancelled.' | Out-Null
        Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
        Invoke-ReviewControl ChatSend
        Find-ReviewControl ChatStatus 'The writing service timed out.' | Out-Null
        Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
        if ($value.Current.Value -cne 'Local test') { throw 'Lost message after cancellation or timeout.' }
        foreach ($number in 1..14) {
            if ($number -gt 1) { $value.SetValue("Local test $number") }
            Invoke-ReviewControl ChatSend
            Find-ReviewControl ChatStatus "Response $number ready." | Out-Null
            Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
            Assert-AccessibleControl "ChatCopy$number" "Copy response $number"
            if ($value.Current.Value) { throw 'Prompt not cleared after response.' }
            if ($CheckChatSizes -and $number -in 3,6,9,12,14) {
                $copyControl = Find-ReviewControl "ChatCopy$number"
                foreach ($delay in 0,850) {
                    Start-Sleep -Milliseconds $delay
                    $rect = $copyControl.Current.BoundingRectangle
                    if ($number -eq 3 -and $delay -eq 0) { $baseline = $rect.Height }
                    if ($rect.IsEmpty -or $copyControl.Current.IsOffscreen -or $rect.Height -lt ($baseline - 1) -or
                        $rect.Bottom -gt $box.Current.BoundingRectangle.Top) {
                        throw "Clipped Copy for reply $number at $($desk.Current.BoundingRectangle) after $delay ms."
                    }
                }
                Write-Output "Visible Copy for reply $number at $($desk.Current.BoundingRectangle)."
                if ($number -in 3,6,9) {
                    $height = switch ($number) { 3 {760} 6 {580} 9 {430} }
                    if ($desk.Current.ProcessId -ne $app.Id -or
                        ![ChatLayoutProbe]::SetWindowPos([IntPtr]$desk.Current.NativeWindowHandle,[IntPtr]::Zero,0,0,660,$height,22)) {
                        throw 'Could not resize the disposable Chat window.'
                    }
                    Start-Sleep -Milliseconds 250
                    if ([Math]::Abs($desk.Current.BoundingRectangle.Height - $height) -gt 1) { throw 'Chat resize did not apply.' }
                }
            }
        }
        if ($CheckChatSizes) {
            $history = Find-ReviewItemByName 'Conversation' 'ScrollViewer'
            $scroll = $history.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            $scroll.SetScrollPercent(-1, 0)
            Invoke-ReviewControl ChatLatest
            Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
            if ($scroll.Current.VerticalScrollPercent -lt 99) { throw 'Jump to latest missed the end.' }
            Write-Output 'Passed scrolling back and jumping to latest.'
        }
        $first = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'ChatCopy1')
        if ($desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $first)) { throw 'First response still present.' }
        Assert-AccessibleControl ChatCopy2 'Copy response 2'
        if ($CheckCopy) {
            & "$PSScriptRoot/Test-ResponseCopy.ps1" ChatCopy14 ChatStatus 'Offline reply' 'The clipboard is unavailable.'
        }
        Invoke-ReviewControl ChatReset
        Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
        Find-ReviewControl ChatAction_feedback | Out-Null
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Chat fixture failed to quit.' }
        Write-Output "Passed $Theme offline Chat cancellation, timeout, retry, focus, copy labels, history limit and reset."
        return
    }

    function Select-ReviewFilter([string]$key) {
        $filter = Find-ReviewControl $key
        $pattern = $filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $pattern.Toggle()
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while ($pattern.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
            if ($watch.Elapsed.TotalSeconds -ge 3) { throw "Filter $key did not become selected." }
            Start-Sleep -Milliseconds 60
        }
    }

    Invoke-ReviewControl FirstUseNotepadButton
    Find-ReviewControl FirstUseNotepadStatus 'Review checking and app exclusions' | Out-Null
    Invoke-ReviewControl FirstUseSampleButton
    Find-ReviewControl CheckingStatus 'Checking the built-in draft only' | Out-Null
    Find-ReviewControl Result '2 suggestions' | Out-Null
    if ($env:TYPEON_QA_SELF_CONTAINED -eq '1') {
        $app.Refresh()
        $checker = Join-Path (Split-Path -Parent $app.Path) 'writing_engine.dll'
        if ($checker -notin $app.Modules.FileName) { throw 'The draft did not load the packaged Rust checker.' }
        Write-Output 'Verified the packaged Rust checker in the live draft.'
    }
    function Assert-VisibleInDesk([string]$key) {
        $control = Find-ReviewControl $key
        $bounds = $control.Current.BoundingRectangle
        $window = $desk.Current.BoundingRectangle
        if ($control.Current.IsOffscreen -or $bounds.Width -le 0 -or
            $bounds.Left -lt $window.Left -or $bounds.Right -gt $window.Right) {
            throw "Control $key is clipped or offscreen."
        }
        return $control
    }
    function Open-FixtureFile([string]$command, [string]$file) {
        if ((Split-Path -Parent (Resolve-Path -LiteralPath $file).Path) -ne $testDir) {
            throw 'Only test fixture files can be opened.'
        }
        if (!('TypeOnFilePicker' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TypeOnFilePicker {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="SendMessageTimeoutW")]
    static extern IntPtr SendText(IntPtr hwnd, uint message, IntPtr length, string text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="SendMessageTimeoutW")]
    static extern IntPtr ReadText(IntPtr hwnd, uint message, IntPtr length, System.Text.StringBuilder text, uint flags, uint timeout, out IntPtr result);
    public static bool SetPath(IntPtr dialog, IntPtr field, string path) {
        IntPtr result;
        var readback = new System.Text.StringBuilder(path.Length + 2);
        return GetAncestor(field, 2) == dialog && GetForegroundWindow() == dialog &&
            SendText(field, 12, IntPtr.Zero, path, 2, 1000, out result) != IntPtr.Zero && result != IntPtr.Zero &&
            ReadText(field, 13, (IntPtr)readback.Capacity, readback, 2, 1000, out result) != IntPtr.Zero &&
            readback.ToString() == path;
    }
    [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW")]
    private static extern IntPtr Click(IntPtr button, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    public static bool Open(IntPtr dialog, IntPtr button) {
        IntPtr result;
        return GetAncestor(button, 2) == dialog && GetForegroundWindow() == dialog &&
            Click(button, 0xF5, IntPtr.Zero, IntPtr.Zero, 2, 2500, out result) != IntPtr.Zero;
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flag);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint relation);
}
'@
        }
        $fileName = $open = $null
        $import = if ($command -eq 'Browse for an application') {
            $desk.FindFirst([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::NameProperty, $command))
        } else { Find-ReviewItemByName $command 'Button' }
        $import.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $descendants = [System.Windows.Automation.TreeScope]::Descendants
        $idProperty = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
        $fieldId = [System.Windows.Automation.PropertyCondition]::new($idProperty, '1148')
        $openId = [System.Windows.Automation.PropertyCondition]::new($idProperty, '1')
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 120
            $active = [TypeOnFilePicker]::GetAncestor([TypeOnFilePicker]::GetForegroundWindow(), 2)
            if (!$active.ToInt64()) { continue }
            $dialog = [Windows.Automation.AutomationElement]::FromHandle($active)
            $owned = [TypeOnFilePicker]::GetWindow($active, 4).ToInt64() -eq $desk.Current.NativeWindowHandle
            if ($owned -and $dialog.Current.ClassName -eq '#32770') {
                $fileName = $dialog.FindFirst($descendants, $fieldId)
                $open = $dialog.FindAll($descendants, $openId) | Where-Object { $_.Current.ClassName -eq 'Button' } | Select-Object -First 1
            }
        } until (($fileName -and $open) -or $watch.Elapsed.TotalSeconds -gt 8)
        if (!$owned -or !$fileName -or !$open -or $open.Current.ProcessId -ne $dialog.Current.ProcessId) {
            throw "Missing TypeOn file dialog. Class=$($dialog.Current.ClassName) owned=$owned field=$([bool]$fileName) button=$([bool]$open)"
        }
        if ($fileName.Current.ClassName -ne 'Edit') {
            $fileName = $fileName.FindFirst($descendants, [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ClassNameProperty, 'Edit'))
        }
        if (!$fileName -or $fileName.Current.ProcessId -ne $app.Id) { throw 'Missing filename editor in the TypeOn picker.' }
        # Let the shell finish applying the initial folder before setting the filename.
        Start-Sleep -Milliseconds 450
        if (![TypeOnFilePicker]::SetPath($active, [IntPtr]$fileName.Current.NativeWindowHandle, $file)) {
            throw 'Unexpected import path or picker focus.'
        }
        if (![TypeOnFilePicker]::Open($active, [IntPtr]$open.Current.NativeWindowHandle)) {
            throw 'Unable to submit the TypeOn file picker.'
        }
    }

    function Test-LocalSnippetImport {
        $file = Join-Path $testDir 'sample-snippets.json'
        @{ schemaVersion = 1; snippets = @(
            @{ name = 'Import welcome'; keyword = 'qa-welcome'; template = 'Thanks for writing.' }
            @{ name = 'Duplicate'; keyword = 'QA-WELCOME'; template = 'Do not replace the first row.' }
        ) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $file -Encoding ascii
        Open-FixtureFile 'Import JSON file' $file
        Find-ReviewItemByName ('1 accepted ' + [char]0xb7 + ' 1 rejected') 'TextBlock' | Out-Null
        $undo = Find-ReviewItemByName 'Undo import' 'Button'
        $undo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewItemByName 'Import undone. Existing snippets were kept.' 'TextBlock' | Out-Null
        Find-ReviewControl SnippetEmpty 'Save a phrase' | Out-Null
        Write-Output 'Passed JSON file import, duplicate rejection and Undo in an isolated snippet library.'
    }

    function Test-WorkspaceRecovery {
        $saved = Get-Content -Raw -LiteralPath $workspaceFile | ConvertFrom-Json
        if ($saved.jobs[0].recoveries -ne 1 -or $saved.jobs[0].state -ne 3 -or
            $saved.jobs[0].findings[0].excerpt -ne 'QA checkpoint 1' -or $saved.jobs[1].state -ne 2) {
            throw 'Startup did not recover the interrupted task and preserve the paused task.'
        }
        $resume = Find-ReviewItemByName 'Resume task' 'Button'
        $resume.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewItemByName 'Approve result' 'Button' | Out-Null
        $report = Find-ReviewItemByName 'Task result' 'TextBox'
        if (!$report.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value.Contains('QA checkpoint 2')) {
            throw 'Resumed task showed the wrong result.'
        }
        $cancel = Find-ReviewItemByName 'Cancel task' 'Button'
        $cancel.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewItemByName 'Clear finished tasks' 'Button' | Out-Null
        $saved = Get-Content -Raw -LiteralPath $workspaceFile | ConvertFrom-Json
        if ($saved.jobs[1].state -ne 5 -or $saved.jobs[0].state -ne 3) {
            throw 'Cancellation did not preserve the other task.'
        }
        Write-Output 'Passed recovery from a saved checkpoint, paused task resume and cancellation.'
    }

    function Test-ExclusionSettings {
        if ($CheckRunningApps) {
            $picker = Find-ReviewItemByName 'Running applications' 'ComboBox'
            $expand = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expand.Expand()
            try {
                $item = [Windows.Automation.PropertyCondition]::new(
                    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
                $watch = [Diagnostics.Stopwatch]::StartNew()
                do {
                    Start-Sleep -Milliseconds 100
                    $entry = $picker.FindFirst([Windows.Automation.TreeScope]::Descendants, $item)
                } until ($entry -or $watch.Elapsed.TotalSeconds -gt 6)
                if (!$entry -or $entry.Current.Name -notlike '*.exe') { throw 'No executable in running app picker.' }
                Write-Output 'Passed running app picker enumeration.'
            } finally { $expand.Collapse() }
        }
        $field = (Find-ReviewControl ExcludedApps).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $save = (Find-ReviewItemByName 'Save exclusions' 'Button').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        if ($CheckFilePickers) {
            # A zero-byte placeholder exercises file selection without running anything.
            $file = Join-Path $testDir 'qa-picked-app.exe'
            [IO.File]::WriteAllBytes($file, [byte[]]@())
            Open-FixtureFile 'Browse for an application' $file
            Find-ReviewControl ExclusionsStatus 'Save exclusions to apply' | Out-Null
            if ($field.Current.Value -notmatch '(^|, )qa-picked-app(\.exe)?$') { throw 'Picker did not queue the app name.' }
            Write-Output 'Passed executable browsing without exposing a full path.'
        }
        $field.SetValue('bad/name.exe')
        $save.Invoke()
        Find-ReviewControl ExclusionsStatus 'Enter executable names' | Out-Null
        $field.SetValue('qa-editor.exe, QA-EDITOR, qa-browser.exe')
        $save.Invoke()
        Find-ReviewControl ExclusionsStatus 'Exclusions saved.' | Out-Null
        $stored = Get-Content -Raw -LiteralPath (Join-Path $testDir 'exclusions.json') | ConvertFrom-Json
        if (($stored -join ', ') -ne 'qa-browser.exe, qa-editor.exe' -or $field.Current.Value -ne ($stored -join ', ')) {
            throw 'Exclusions were not normalized and saved consistently.'
        }
        Write-Output 'Passed invalid name rejection and app exclusion deduplication and persistence.'
    }

    function Test-CustomSelectionTab {
        Invoke-ReviewControl AddSelectionTabButton
        $nameField = (Find-ReviewControl SelectionTabName).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $prompt = (Find-ReviewControl SelectionTabPrompt).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $save = (Find-ReviewItemByName 'Save tab' 'Button').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        $nameField.SetValue('improve')
        $prompt.SetValue('Use short sentences.')
        $save.Invoke()
        Find-ReviewControl SelectionTabStatus 'Choose a unique tab name.' | Out-Null
        $nameField.SetValue('Plain language')
        $save.Invoke()
        Find-ReviewControl SelectionTabStatus 'Tab saved.' | Out-Null
        Invoke-ReviewControl MoveSelectionTabUp
        Find-ReviewControl SelectionTabStatus 'Tab order saved.' | Out-Null
        $path = Join-Path $profilePath 'selection-tabs.json'
        $tabs = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
        if ($tabs[-2].name -ne 'Plain language' -or $tabs[-2].prompt -ne 'Use short sentences.') {
            throw 'Custom selection tab order or prompt did not persist.'
        }
        Invoke-ReviewControl RemoveSelectionTabButton
        Find-ReviewControl SelectionTabStatus 'Tab removed.' | Out-Null
        if ((Get-Content -Raw -LiteralPath $path | ConvertFrom-Json).name -contains 'Plain language') {
            throw 'Removed tab persisted.'
        }
        Write-Output 'Passed custom tab validation, save, reorder and removal.'
    }

    function Test-ChatLayout {
        $buttons = @()
        foreach ($command in 'summarize','explain','brainstorm','feedback') {
            $key = "ChatAction_$command"
            $control = Assert-VisibleInDesk $key
            $bounds = $control.Current.BoundingRectangle
            if (!$control.Current.IsKeyboardFocusable -or !$control.Current.Name -or $bounds.Height -le 0) {
                throw "Chat command $command needs a keyboard target and an accessible name."
            }
            foreach ($prior in $buttons) {
                if ($bounds.IntersectsWith($prior) -and
                    [Math]::Min($bounds.Right,$prior.Right) - [Math]::Max($bounds.Left,$prior.Left) -gt 1 -and
                    [Math]::Min($bounds.Bottom,$prior.Bottom) - [Math]::Max($bounds.Top,$prior.Top) -gt 1) {
                    throw "Chat command $command overlaps another command."
                }
            }
            $buttons += $bounds
        }
        if ($CheckContrast) {
            $inputBox = Find-ReviewControl ChatPrompt 'Chat message'
            $value = $inputBox.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            if (!$value.Current.IsReadOnly) { throw 'Use the isolated HighContrast fixture.' }
            $inputBox.SetFocus()
            $watch = [Diagnostics.Stopwatch]::StartNew()
            while ($inputBox.Current.ItemStatus -ne 'Outlined') {
                if ($watch.Elapsed.TotalSeconds -gt 5) { throw "Missing Chat focus outline ($($inputBox.Current.ItemStatus))." }
                Start-Sleep -Milliseconds 100
            }
            Assert-AccessibleControl ChatPrompt 'Chat message' -Focused
            Assert-VisibleInDesk ChatPrompt | Out-Null
        }
        $last = Find-ReviewControl ChatAction_feedback
        $last.SetFocus()
        Assert-AccessibleControl ChatAction_feedback 'Give feedback' -Focused
        if ($CheckContrast) {
            $watch.Restart()
            while ($inputBox.Current.ItemStatus -ne 'Hidden') {
                if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'Chat focus outline remained after focus left the prompt.' }
                Start-Sleep -Milliseconds 100
            }
            Write-Output 'Passed contrast focus outline, system text brush, keyboard focus and dismissal.'
        }
        Invoke-ReviewControl ChatAction_feedback
        Find-ReviewControl ChatStatus 'Connect ChatGPT or a writing service' | Out-Null
        $connect = Find-ReviewControl ChatConnections
        $connect.SetFocus()
        Start-Sleep -Milliseconds 300
        Assert-AccessibleControl ChatConnections 'Open Connections' -Focused
        Assert-VisibleInDesk ChatConnections | Out-Null
        $back = Find-ReviewControl ChatBack
        $back.SetFocus()
        Start-Sleep -Milliseconds 300
        Assert-AccessibleControl ChatBack 'Return to Writing tools' -Focused
        Assert-VisibleInDesk ChatBack | Out-Null
        Write-Output "Passed Chat keyboard focus, disconnected guidance and command bounds. First button height $($buttons[0].Height) pixels."
    }

    function Test-DeskNavigation {
        foreach ($destination in 'Suggestions','Chat','WritingTools','Privacy','Connections','GetStarted','Preferences','Proofread') {
            $key = "Open$destination"
            Invoke-ReviewControl $key
            $current = Assert-VisibleInDesk $key
            if (!$current.Current.IsKeyboardFocusable -or $current.Current.ItemStatus -ne 'Current page') {
                throw "Missing keyboard navigation or current page announcement for $destination."
            }
            if ($destination -eq 'Chat') { Test-ChatLayout }
            if ($destination -eq 'Suggestions') {
                Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
                Assert-VisibleInDesk FilterAllSuggestions | Out-Null
            }
            if ($destination -eq 'Proofread') { Assert-VisibleInDesk Sample | Out-Null }
            if ($destination -eq 'Privacy') { Test-ExclusionSettings }
            if ($destination -eq 'WritingTools') { Assert-VisibleInDesk SnippetTool | Out-Null }
            if ($destination -eq 'Preferences') { Assert-VisibleInDesk SettingsSection | Out-Null }
        }
        foreach ($name in 'Personal dictionary','Appearance and launcher','Keyboard shortcuts',
            'Selection popup','ChatGPT models','Language and suggestions') {
            $search = Assert-VisibleInDesk LauncherSearch
            $box = $search.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty, 'TextBox'))
            $box.SetFocus()
            $query = if ($name -eq 'Personal dictionary') { 'dictio' } else { $name }
            $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($query)
            Invoke-ReviewControl LauncherSearch
            $picker = Assert-VisibleInDesk SettingsSection
            $selected = $picker.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selected.Count -ne 1 -or $selected[0].Current.Name -ne $name) { throw "Failed to find $name via search." }
            if ($name -eq 'Selection popup') { Test-CustomSelectionTab }
        }
        Invoke-ReviewControl OpenProofread
        Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
        Write-Output "Passed all destinations and settings search at $($desk.Current.BoundingRectangle.Width) pixels."
    }
    if ($CheckNavigation) {
        Assert-AccessibleControl Sample 'Your draft' -Focused
        $alternate = if ($Theme -eq 'Dark') { 'Light' } else { 'Dark' }
        foreach ($mode in $alternate,$Theme) {
            Invoke-ReviewControl PopupTheme
            $item = Find-ReviewItemByName $mode 'ToggleMenuFlyoutItem'
            $item.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
            $watch = [Diagnostics.Stopwatch]::StartNew()
            while ((Find-ReviewControl PopupTheme).Current.HelpText -ne "Current theme: $mode") {
                if ($watch.Elapsed.TotalSeconds -ge 5) { throw "Theme did not change to $mode." }
                Start-Sleep -Milliseconds 100
            }
            $path = Join-Path $profilePath 'appearance.json'
            do {
                # Do not hold a deny-delete handle across the atomic replace.
                $stream = [IO.File]::Open($path, 'Open', 'Read', [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
                try {
                    $reader = [IO.StreamReader]::new($stream)
                    try { $saved = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                } finally { $stream.Dispose() }
                if ($saved.mode -eq $mode) { break }
                if ($watch.Elapsed.TotalSeconds -ge 5) { throw "Theme $mode did not persist." }
                Start-Sleep -Milliseconds 50
            } while ($true)
        }
        Write-Output "Passed live theme change to $alternate and back to $Theme with local persistence."
        Test-DeskNavigation
        Invoke-ReviewControl OpenWritingTools
        Invoke-ReviewControl SnippetTool
        Assert-AccessibleControl SnippetSearch 'Find by name or keyword' -Focused
        Find-ReviewControl SnippetEmpty 'Save a phrase' | Out-Null
        Find-ReviewItemByName 'Import JSON file' 'Button' | Out-Null
        if ($CheckFilePickers) { Test-LocalSnippetImport }
        Invoke-ReviewControl NewSnippet
        $builder = Find-ReviewControl SnippetBuilder
        $builder.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        (Find-ReviewControl SnippetFieldName).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Status')
        (Find-ReviewControl SnippetChoices).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("A|B`r`nDone")
        Invoke-ReviewControl InsertSnippetField
        Find-ReviewControl SnippetExample 'Preview: A|B' | Out-Null
        $source = (Find-ReviewControl SnippetTemplate).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        if ($source.Current.Value -cne '{{Status|A\|B|Done}}') { throw 'Field escaping did not round trip.' }
        Invoke-ReviewControl CancelSnippet
        Write-Output 'Passed visual snippet builder, escaping and preview.'
        foreach ($keyword in 'qa-note','QA-NOTE') {
            Invoke-ReviewControl NewSnippet
            foreach ($entry in @{ SnippetName = 'Follow up'; SnippetKeyword = $keyword; SnippetTemplate = "Follow up $keyword." }.GetEnumerator()) {
                (Find-ReviewControl $entry.Key).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($entry.Value)
            }
            if ($keyword -ceq 'qa-note') {
                # Match SnippetLibrary's per-profile mutex. Only the disposable
                # profile is blocked. Verify the dispatcher answers before release.
                $file = [IO.Path]::GetFullPath((Join-Path $profilePath 'snippets/local.json'))
                $sha = [Security.Cryptography.SHA256]::Create()
                try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($file.ToUpperInvariant()))).Replace('-','') }
                finally { $sha.Dispose() }
                $gate = [Threading.Mutex]::new($false, "Local\TypeOn.Snippets.$hash")
                try {
                    if (!$gate.WaitOne(1000)) { throw 'Could not isolate the snippet save.' }
                    try {
                        $latency = [Diagnostics.Stopwatch]::StartNew()
                        Invoke-ReviewControl SaveSnippet
                        $condition = [Windows.Automation.PropertyCondition]::new(
                            [Windows.Automation.AutomationElement]::AutomationIdProperty, 'SaveSnippet')
                        $pending = $desk.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
                        if (!$pending -or $pending.Current.IsEnabled -or $latency.Elapsed.TotalSeconds -ge 4) {
                            throw 'The snippet editor did not respond with a pending save under storage contention.'
                        }
                    } finally { $gate.ReleaseMutex() }
                } finally { $gate.Dispose() }
                Write-Output 'The snippet editor remained responsive while its personal file was locked.'
            } else {
                Invoke-ReviewControl SaveSnippet
            }
            if ($keyword -ceq 'qa-note') {
                Find-ReviewControl SnippetStatus 'Snippet saved.' | Out-Null
                Assert-AccessibleControl SnippetSearch 'Find by name or keyword' -Focused
                if ($CheckCopy) {
                    & "$PSScriptRoot/Test-ResponseCopy.ps1" CopySnippet SnippetStatus 'Follow up qa-note.' 'The clipboard is unavailable.' 'Snippet copied.'
                }
            } else {
                Find-ReviewControl SnippetStatus "Keyword 'QA-NOTE' is already used by 'Follow up'" | Out-Null
                $draftValue = (Find-ReviewControl SnippetTemplate).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
                if ($draftValue.Current.Value -cne 'Follow up QA-NOTE.') { throw 'Duplicate rejection lost the unsaved text.' }
                Invoke-ReviewControl CancelSnippet
            }
        }
        Invoke-ReviewControl EditSnippet
        $stored = (Find-ReviewControl SnippetTemplate).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        if ($stored.Current.Value -cne 'Follow up qa-note.') { throw 'The first snippet was overwritten.' }
        Invoke-ReviewControl CancelSnippet
        Write-Output 'Passed personal snippet save, duplicate rejection, draft preservation and reopening.'
        Invoke-ReviewControl NewSnippet
        Invoke-ReviewControl CancelSnippet
        Assert-AccessibleControl SnippetSearch 'Find by name or keyword' -Focused
        Invoke-ReviewControl ReturnFromTool
        Assert-AccessibleControl SnippetTool 'Manage snippets' -Focused
        foreach ($tool in 'RubricTool','LetterTool') {
            Invoke-ReviewControl $tool
            Find-ReviewControl GuidedWritingStatus 'Open Connections' | Out-Null
        }
        foreach ($tool in 'VoiceTool','WorkspaceTool') {
            Invoke-ReviewControl $tool
            Assert-AccessibleControl ReturnFromTool 'Back to Writing tools' -Focused
            if ($tool -eq 'VoiceTool') {
                Find-ReviewItemByName 'Connect a TypeOn service account in Connections to use Personal Voice.' 'TextBlock' | Out-Null
            } else {
                # The test profile is disposable and has no service account.
                $enable = Find-ReviewItemByName 'Enable workspace' 'ToggleSwitch'
                $toggle = $enable.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) { $toggle.Toggle() }
                if ($CheckWorkspaceRecovery) { Test-WorkspaceRecovery }
                $notes = Find-ReviewItemByName 'Task text' 'TextBox'
                if ($CheckFilePickers) {
                    $attachment = Join-Path $testDir 'workspace-notes.txt'
                    $sourceText = 'Check the accessible names.'
                    Set-Content -LiteralPath $attachment -Value $sourceText -Encoding ascii
                    Open-FixtureFile 'Add files' $attachment
                    Find-ReviewItemByName 'Remove selected' 'Button' | Out-Null
                }
                $sample = 'Record the three open items for the launch review.'
                $notes.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($sample)
                $start = Find-ReviewItemByName 'Start task' 'Button'
                $start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                if ($CheckFilePickers) {
                    Find-ReviewControl WorkspaceTaskStatus 'Running' | Out-Null
                    $pause = Find-ReviewItemByName 'Pause task' 'Button'
                    $pause.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                    Find-ReviewControl WorkspaceTaskStatus 'Paused' | Out-Null
                    $record = Join-Path $profilePath 'workspaces/local/workspace.json'
                    $paused = (Get-Content -Raw -LiteralPath $record | ConvertFrom-Json).jobs[-1]
                    if ($paused.text -cne $sample -or $paused.state -ne 2 -or $paused.findings.Count -ne 1) {
                        throw 'Pause did not preserve the first source of the active task.'
                    }
                    # Stay paused beyond the isolated worker's 3-second checkpoint delay.
                    Start-Sleep -Milliseconds 3200
                    $saved = (Get-Content -Raw -LiteralPath $record | ConvertFrom-Json).jobs[-1]
                    if ($saved.id -ne $paused.id -or $saved.state -ne 2 -or $saved.findings.Count -ne 1) {
                        throw 'The paused task continued processing.'
                    }
                    $resume = Find-ReviewItemByName 'Resume task' 'Button'
                    $resume.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
                $approve = Find-ReviewItemByName 'Approve result' 'Button'
                if ($CheckFilePickers) {
                    $finished = (Get-Content -Raw -LiteralPath $record | ConvertFrom-Json).jobs[-1]
                    if ($finished.id -ne $paused.id -or $finished.state -ne 3 -or $finished.findings.Count -ne 2 -or
                        $finished.findings[0].excerpt -cne $paused.findings[0].excerpt) {
                        throw 'Resume failed to finish exactly the remaining source.'
                    }
                    Write-Output 'Passed Pause during processing, durable progress and Resume to approval.'
                }
                $result = Find-ReviewItemByName 'Task result' 'TextBox'
                $report = $result.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
                if ($CheckFilePickers -and !$report.Contains($sourceText)) {
                    throw 'The workspace result did not include the attached file text.'
                }
                if (!$report.Contains($sample)) {
                    throw 'The local workspace result did not contain the supplied task text.'
                }
                $approve.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Find-ReviewItemByName 'Clear finished tasks' 'Button' | Out-Null
                if ($CheckFilePickers) {
                    $remove = Find-ReviewItemByName 'Remove selected' 'Button'
                    $remove.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    Find-ReviewItemByName ('Source removed. This task' + [char]0x2019 + 's content was cleared.') 'TextBlock' | Out-Null
                    Write-Output 'Passed workspace file attachment, approval and removal of derived content.'
                }
                foreach ($route in 'Open agent','Mail review','Connected agents') {
                    $open = Find-ReviewItemByName $route 'Button'
                    $open.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    if ($route -eq 'Connected agents') {
                        Find-ReviewItemByName 'A signed-in account with workspace access is required for connected agents.' 'TextBlock' | Out-Null
                    } else {
                        Find-ReviewControl ReturnFromTool 'Back to Workspace' | Out-Null
                        if ($route -eq 'Mail review') {
                            Find-ReviewItemByName 'Open .eml files' 'Button' | Out-Null
                            if ($CheckFilePickers) {
                                $mailFile = Join-Path $testDir 'local-review.eml'
                                @('From: Alex <alex@example.test>', 'To: River <river@example.test>',
                                  'Subject: Offline review sample', 'Content-Type: text/plain; charset=utf-8',
                                  '', 'Please review this document by Friday.') | Set-Content -LiteralPath $mailFile -Encoding ascii
                                Open-FixtureFile 'Open .eml files' $mailFile
                                Find-ReviewItemByName 'Offline review sample' 'TextBlock' | Out-Null
                                Write-Output 'Passed local mail import and subject display.'
                            }
                        } else {
                            $field = Find-ReviewItemByName 'Draft' 'RichEditBox'
                            $value = $field.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern)
                            $original = 'In the event that Amina approves, ship 12 crates prior to June 15.'
                            Add-Type -AssemblyName System.Windows.Forms
                            # Verify the product's initial focus without moving it from the test.
                            $focusWait = [Diagnostics.Stopwatch]::StartNew()
                            while (!$field.Current.HasKeyboardFocus -and $focusWait.Elapsed.TotalSeconds -lt 4) {
                                Start-Sleep -Milliseconds 50
                            }
                            if (!$field.Current.HasKeyboardFocus -or $field.Current.IsOffscreen -or $field.Current.ProcessId -ne $app.Id -or
                                ![Windows.Automation.Automation]::Compare($field,[Windows.Automation.AutomationElement]::FocusedElement) -or
                                $value.DocumentRange.GetText(-1).Trim().Length -ne 0) {
                                $focused = [Windows.Automation.AutomationElement]::FocusedElement
                                $sameProcess = $focused -and $focused.Current.ProcessId -eq $app.Id
                                $empty = $value.DocumentRange.GetText(-1).Trim().Length -eq 0
                                throw "The isolated writing agent editor must be focused and empty. Focused=$($field.Current.HasKeyboardFocus), app active=$sameProcess, empty=$empty, offscreen=$($field.Current.IsOffscreen)."
                            }
                            [System.Windows.Forms.SendKeys]::SendWait($original)
                            foreach ($verb in 'Preview','Accept','Undo') {
                                $action = Find-ReviewItemByName $verb 'Button'
                                $action.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                                $expected = if ($verb -eq 'Accept') { 'If Amina approves, ship 12 crates before June 15.' } else { $original }
                                $watch = [Diagnostics.Stopwatch]::StartNew()
                                while ($value.DocumentRange.GetText(-1).TrimEnd("`r","`n") -cne $expected) {
                                    if ($watch.Elapsed.TotalSeconds -gt 4) { throw "Unexpected agent draft after $verb." }
                                    Start-Sleep -Milliseconds 80
                                }
                            }
                        }
                        Invoke-ReviewControl ReturnFromTool
                    }
                }
                Write-Output 'Passed a local workspace task, writing agent preview, acceptance and Undo, mail navigation and the offline connector prompt.'
            }
            Invoke-ReviewControl ReturnFromTool
            Assert-AccessibleControl $tool '' -Focused
        }
        Invoke-ReviewControl OpenProofread
        Write-Output 'Passed offline guided writing, snippet editing and cancellation, voice, workspace and return focus.'
    }
    Assert-AccessibleControl Sample 'Your draft'
    Assert-AccessibleControl SampleSuggestionPicker 'Choose a suggestion'
    Assert-AccessibleControl PreviousDraftSuggestion 'Previous suggestion'
    Assert-AccessibleControl NextDraftSuggestion 'Next suggestion'
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling. replace teh with the' | Out-Null
    Assert-AccessibleControl JumpToSuggestions 'Review 2 suggestions'
    $expand = $desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'Expand workspace'))
    if ($expand -and !$expand.Current.IsOffscreen) {
        $initialWidth = $desk.Current.BoundingRectangle.Width
        $expand.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $compact = Find-ReviewControl PopupWidth 'Use compact view'
        $expandedWidth = $desk.Current.BoundingRectangle.Width
        if ($expandedWidth -le $initialWidth) { throw 'Expand workspace did not increase the window width.' }
        if ($CheckNavigation) { Test-DeskNavigation }
        Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
        $compact.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewControl PopupWidth 'Expand workspace' | Out-Null
        Assert-AccessibleControl JumpToSuggestions 'Review 2 suggestions'
        if ($desk.Current.BoundingRectangle.Width -ne $initialWidth) { throw 'Compact view did not restore the original width.' }
        Write-Output "Passed workspace resize from $initialWidth to $expandedWidth pixels and back."
    } else {
        Write-Output 'Skipped workspace expansion because the control was unavailable.'
    }
    Select-ReviewFilter FilterGrammarSuggestions
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 1. Grammar. replace is with are' | Out-Null
    $shortcut = Find-ReviewControl JumpToSuggestions
    if ($shortcut.Current.Name -ne 'Review 1 suggestion') {
        throw "Grammar shows one suggestion, but the shortcut says '$($shortcut.Current.Name)'."
    }
    Invoke-ReviewControl JumpToSuggestions
    Assert-AccessibleControl FilterGrammarSuggestions 'Grammar' -Focused
    Select-ReviewFilter FilterStyleSuggestions
    Find-ReviewControl Result 'Nothing in this category' | Out-Null
    Assert-AccessibleControl JumpToSuggestions 'Review all suggestions'
    Invoke-ReviewControl JumpToSuggestions
    Assert-AccessibleControl FilterAllSuggestions 'All' -Focused
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
    Invoke-ReviewControl NextDraftSuggestion
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 2 of 2. Grammar. replace is with are' | Out-Null
    Invoke-ReviewControl PreviousDraftSuggestion
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion'
    Assert-AccessibleControl DismissDraftSuggestion 'Dismiss suggestion'
    Assert-AccessibleControl LocateDraftSuggestion 'Show '
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result 'All suggestions dismissed' | Out-Null
    Assert-AccessibleControl UndoDismissed 'Undo last dismissal' -Focused
    Assert-AccessibleControl RestoreDismissed 'Restore all dismissed suggestions'
    # The compact layout has a return link and a shortcut above the review.
    $return = $desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReturnToDraft'))
    if ($return -and $return.Current.IsEnabled -and $return.Current.IsKeyboardFocusable) {
        Invoke-ReviewControl ReturnToDraft
        Assert-AccessibleControl Sample 'Your draft' -Focused
        Assert-AccessibleControl JumpToSuggestions 'Review dismissed suggestions'
        Invoke-ReviewControl JumpToSuggestions
        Assert-AccessibleControl UndoDismissed 'Undo last dismissal' -Focused
    }
    Invoke-ReviewControl UndoDismissed
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 1. Grammar. replace is with are' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result 'All suggestions dismissed' | Out-Null
    Invoke-ReviewControl RestoreDismissed
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 2 of 2. Grammar. replace is with are' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl AcceptAllSampleSuggestions
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    Invoke-ReviewControl UndoDraft
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Invoke-ReviewControl RedoDraft
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    $editor = (Find-ReviewControl Sample).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($editor.Current.Value.Trim() -ne 'Please attach the invoice. The files are ready.') { throw 'Unexpected edited draft.' }
    $editor.SetValue('It is late. do she needs help?')
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Invoke-ReviewControl AcceptAllSampleSuggestions
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    if ($editor.Current.Value.Trim() -cne 'It is late. Does she need help?') { throw 'Question edits did not compose.' }
    Invoke-ReviewControl UndoDraft
    Find-ReviewControl Result '2 suggestions' | Out-Null
    if ($editor.Current.Value.Trim() -cne 'It is late. do she needs help?') { throw 'Question edits did not undo together.' }
    $editor.SetValue(('Plan ahead. ' * 220).TrimEnd())
    Find-ReviewControl DocumentMetrics '440 words' | Out-Null
    $editor.SetValue(('Review this draft. ' * 900).TrimEnd())
    $editor.SetValue('We was ready.')
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Find-ReviewControl DocumentMetrics '3 words' | Out-Null
    if ($editor.Current.Value.Trim() -cne 'We was ready.') { throw 'Metrics changed the draft.' }
    Write-Output 'Passed long draft metrics and immediate replacement with a short draft.'
    Invoke-ReviewControl OpenPreferences
    Assert-AccessibleControl SettingsSection 'Preferences section'
    Invoke-ReviewControl OpenConnections
    Assert-AccessibleControl ConnectTypeOnAccount 'Connect account'
    # Empty credentials must fail locally without changing the active profile.
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Enter the TypeOn service address' | Out-Null
    Assert-AccessibleControl SyncAddress 'TypeOn service address' -Focused
    $address = (Find-ReviewControl SyncAddress).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $address.SetValue('https://sync.example.test')
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Use 1 to 64' | Out-Null
    Assert-AccessibleControl AccountId 'Account ID' -Focused
    $account = (Find-ReviewControl AccountId).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $account.SetValue('fixture')
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Enter the full TypeOn access key' | Out-Null
    Assert-AccessibleControl AccessKey 'TypeOn access key' -Focused
    Find-ReviewControl ActiveAccount 'Using preferences stored on this device' | Out-Null
    Assert-AccessibleControl ConnectTypeOnAccount 'Connect account'
    Invoke-ReviewControl OpenProofread
    Find-ReviewControl Result '1 suggestion' | Out-Null
    if ($CheckReopen) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TypeOnReviewFocus {
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    public static IntPtr ForegroundRoot() { return GetAncestor(GetForegroundWindow(), 2); }
}
'@
        $unsaved = 'This draft is still open. We was ready for teh trip.'
        $editor.SetValue($unsaved)
        Find-ReviewControl Result '2 suggestions' | Out-Null
        $other = $repeat = $blockedOwner = $null
        try {
            $secondProfile = Join-Path $testDir 'other'
            # Reserve the second profile's optional PID mapping name with a different
            # kernel object. Its desktop must still launch when the mapping is unavailable.
            $hash = [Security.Cryptography.SHA256]::Create()
            try {
                $normalized = [IO.Path]::GetFullPath($secondProfile).ToUpperInvariant()
                $identity = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($normalized))).Replace('-', '')
            } finally { $hash.Dispose() }
            $blockedOwner = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, "Local\TypeOn.Owner.$identity")
            $secondTrace = Join-Path $testDir 'other.tsv'
            $secondOptions = @('--write', '--qa-review-window', '--qa-draft-only',
                ('"--preferences-dir=' + $secondProfile + '"'),
                ('"--focus-trace=' + $secondTrace + '"'),
                ('"--exclusions-file=' + $testDir + '\other-exclusions.json"'))
            $other = Start-Process -FilePath $app.Path -WindowStyle Hidden -ArgumentList $secondOptions -PassThru
            $otherOwner = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $other.Id)
            $secondDesk = $null
            $welcome = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'FirstUseSampleButton')
            $sampleButton = $null
            for ($i = 0; $i -lt 40; $i++) {
                if ($other.HasExited) { throw 'The independent profile did not stay open.' }
                Start-Sleep -Milliseconds 250
                $secondDesk = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $otherOwner) |
                    Where-Object { $_.Current.Name -eq 'TypeOn Floating Popup' } | Select-Object -First 1
                if ($secondDesk) {
                    $sampleButton = $secondDesk.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $welcome)
                    if ($sampleButton -and $sampleButton.Current.IsKeyboardFocusable) { break }
                }
            }
            if (!$sampleButton) { throw 'The independent writing desk did not load the welcome page.' }
            if (!(Select-String -LiteralPath $secondTrace -Pattern 'ProfileActivationUnavailable' -Quiet)) {
                throw 'The independent profile did not exercise activation fallback.'
            }
            Write-Output 'Passed startup with the optional activation mapping unavailable.'
            # A hidden process launch does not necessarily transfer keyboard focus.
            # Put it on a real control in the second profile before testing reopen.
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $retryAt = 0
            $foreground = $false
            do {
                if ($other.HasExited) { throw 'The independent profile exited before the focus check.' }
                if ($watch.ElapsedMilliseconds -ge $retryAt) {
                    $sampleButton.SetFocus()
                    $retryAt = $watch.ElapsedMilliseconds + 500
                }
                # WinUI can publish focus before the top-level activation completes.
                # Require both signals in the same poll before testing the relaunch.
                $foreground = $sampleButton.Current.HasKeyboardFocus -and
                    [TypeOnReviewFocus]::ForegroundRoot().ToInt64() -eq $secondDesk.Current.NativeWindowHandle
                if ($foreground) { break }
                Start-Sleep -Milliseconds 100
            } while ($watch.Elapsed.TotalSeconds -lt 5)
            if (!$foreground) {
                throw 'The independent writing desk did not receive focus.'
            }
            Find-ReviewControl Result '2 suggestions' | Out-Null
            $repeat = Start-Process -FilePath $app.Path -WindowStyle Hidden -ArgumentList $arguments -PassThru
            if (!$repeat.WaitForExit(12000) -or $repeat.ExitCode -ne 0) { throw 'Duplicate launch did not exit cleanly.' }
            $watch = [Diagnostics.Stopwatch]::StartNew()
            while ([TypeOnReviewFocus]::ForegroundRoot().ToInt64() -ne $desk.Current.NativeWindowHandle) {
                if ($watch.Elapsed.TotalSeconds -gt 5) {
                    if ([TypeOnReviewFocus]::ForegroundRoot().ToInt64() -eq $secondDesk.Current.NativeWindowHandle) {
                        throw 'The second profile remained in front after relaunch.'
                    }
                    throw 'The original writing desk did not regain focus.'
                }
                Start-Sleep -Milliseconds 150
            }
            Find-ReviewControl Result '2 suggestions' | Out-Null
            if ($editor.Current.Value.Trim() -cne $unsaved -or $other.HasExited) {
                throw 'Reopening changed the original draft or closed the independent profile.'
            }
            Write-Output 'Passed profile isolation, repeat launch, focus recovery and preservation of unsaved text.'
        } finally {
            if ($blockedOwner) { $blockedOwner.Dispose() }
            foreach ($process in $repeat,$other) {
                if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            }
        }
    }
    $beforeQuit = $editor.Current.Value
    Request-SettingsQuit
    Find-ReviewControl CloseButton 'Cancel' | Out-Null
    Invoke-ReviewControl CloseButton
    Find-ReviewControl Sample | Out-Null
    if ($editor.Current.Value -cne $beforeQuit) { throw 'Canceling Quit changed the draft.' }
    Request-SettingsQuit
    if ($CheckReopen) {
        Find-ReviewControl PrimaryButton 'Save' | Out-Null
        Invoke-ReviewControl PrimaryButton
        $inputBox = Find-ReviewItemByName 'Draft title' 'TextBox'
        $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Tray test')
        Invoke-ReviewControl PrimaryButton
    } else {
        Find-ReviewControl SecondaryButton 'Discard changes' | Out-Null
        Invoke-ReviewControl SecondaryButton
    }
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Settings Quit failed to exit cleanly.' }
    $welcomeState = Get-Content -LiteralPath (Join-Path $profilePath 'first-use.json') -Raw | ConvertFrom-Json
    if ($welcomeState.finished -ne $true) { throw 'Welcome completion was not persisted before exit.' }
    if ($CheckReopen) {
        $files = @(Get-ChildItem -LiteralPath (Join-Path $profilePath 'drafts') -Filter '*.json')
        if ($files.Count -ne 1) { throw 'Expected exactly one saved draft.' }
        $saved = Get-Content -LiteralPath $files[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($saved.title -cne 'Tray test' -or $saved.versions[-1].text -cne $unsaved) {
            throw 'Save before Quit did not preserve the draft.'
        }
        Write-Output 'Passed Settings Quit, cancel with the draft intact, and saving the exact draft before exit.'
        $app = Start-Process -FilePath (Resolve-Path -LiteralPath $AppPath).Path -WindowStyle Hidden -PassThru -ArgumentList $arguments
        $desk = Wait-DraftDesk $app
        Find-ReviewControl Sample | Out-Null
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Relaunched profile did not quit cleanly.' }
        Write-Output 'Passed returning directly to the editor after completing welcome and restarting.'
    } else {
        Write-Output 'Passed Settings Quit, cancel with the draft intact, and confirmed discard in the test profile.'
    }
    Write-Output "Passed $Theme UI Automation names, keyboard focus, welcome, review, dismissal, restore, bulk accept, undo, redo, live checking, sign-in validation and navigation."
} finally {
    if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
}
