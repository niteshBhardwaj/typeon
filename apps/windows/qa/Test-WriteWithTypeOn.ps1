param([Parameter(Mandatory)][string]$OutputDirectory, [string]$AppPath, [string]$EditorPath,
    [switch]$Stale, [switch]$Dark, [switch]$NoDot, [switch]$HideApp, [switch]$Desk, [switch]$SimulatedProvider,
    [switch]$Shortcut, [switch]$CopyOnly, [switch]$InvokeDot, [switch]$Launcher, [switch]$Standalone)
# Exercise only the disposable desktop profile and the synthetic native editor.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
$root = Split-Path -Parent $PSScriptRoot
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
if (!$AppPath) { $AppPath = "$root/WritingAssistant/$runtime/WritingAssistant.exe" }
if (!$EditorPath) { $EditorPath = "$root/WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe" }
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances and test editors before the writing check.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = "$folder\focus.tsv"
$profilePath = (New-Item -ItemType Directory -Path "$folder\profile").FullName
$theme = if ($Dark) { 'Dark' } else { 'Light' }
@{mode=$theme} | ConvertTo-Json | Set-Content "$profilePath\appearance.json" -Encoding ascii
$hiddenApps = @()
if ($HideApp) { $hiddenApps += 'WritingAssistant.TestEditor.exe' }
$copyApps = @()
if ($CopyOnly) { $copyApps += 'WritingAssistant.TestEditor.exe' }
@{show=(!$NoDot);hiddenApps=$hiddenApps;copyOnlyApps=$copyApps} | ConvertTo-Json | Set-Content "$profilePath\writing-dot.json" -Encoding ascii
$options = @('--qa-test-editor-only', ('"--preferences-dir=' + $profilePath + '"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
if ($Desk) {
    $options = @('--write','--qa-draft-only','--qa-review-window') + $options[1..3]
    '{"finished":true}' | Set-Content "$profilePath\first-use.json" -Encoding ascii
}
if ($SimulatedProvider) {
    $source = Join-Path (Split-Path (Split-Path $AppPath)) 'MainWindow.Write.cs'
    if (!(Test-Path $source) -or !(Select-String -LiteralPath $source -SimpleMatch 'Offline writing fixture' -Quiet)) {
        throw 'Use only the isolated Writing fixture for provider simulations.'
    }
}
$assistant = $fixture = $null
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor = New-Object InlineProbe+Point
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
function Find-WritingControl([string]$id) {
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $key = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner)) {
        $el = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $key)
        if ($el -and $el.Current.IsEnabled -and !$el.Current.IsOffscreen) { return $el }
    }
}
function Get-WritingControl([string]$id) {
    Wait-InlineResult $id { Find-WritingControl $id }
}
function Invoke-WritingControl([string]$id) {
    $item = Get-WritingControl $id
    $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Get-Value($el) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Set-Value($el,[string]$value) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value) }
try {
    $assistant = Start-Process -FilePath $AppPath -WindowStyle Hidden -ArgumentList $options -PassThru
    if ($Desk) {
        $fixture = $assistant
        . (Join-Path $PSScriptRoot 'DraftProbe.ps1')
        Wait-DraftDesk $assistant | Out-Null
        $field = Get-WritingControl 'Sample'
        Invoke-WritingControl 'DeskWritingDot'
    } else {
        $startup = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path $trace) -or !(Select-String -LiteralPath $trace -SimpleMatch 'FloatingLauncherShown' -Quiet)) {
            if ($assistant.HasExited -or $startup.Elapsed.TotalSeconds -gt 25) { throw 'TypeOn did not start.' }
            Start-Sleep -Milliseconds 100
        }
        $fixture = Start-Process -FilePath $EditorPath -ArgumentList ('"--writing-fixture=' + $folder + '\editor.json"') -PassThru
        $field = Wait-InlineResult 'empty test field' { Find-OwnedElement $fixture 'Copied preview' -Edit }
        $fixture.Refresh()
        [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
        $field.SetFocus()
        if ((Get-Value $field) -ne '') { throw 'Expected a blank starting field.' }
        if ($NoDot -or $HideApp) {
            Start-Sleep -Seconds 2
            if ((Find-WritingControl 'ExternalWritingDot') -or (Select-String -LiteralPath $trace -SimpleMatch 'WritingDotShown' -Quiet)) {
                throw 'The disabled marker appeared.'
            }
            Write-Output 'PASS disabled writing dot'
            if (!(Select-String -LiteralPath $trace -SimpleMatch 'Captured' -Quiet)) { throw 'The editor was not being checked.' }
            if (!$Shortcut) { return }
        }
        if ($Launcher -or $Standalone) {
            Wait-InlineResult 'blank editor capture' { Select-String -LiteralPath $trace -SimpleMatch 'WritingDotShown' -Quiet } | Out-Null
            $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
            $badge = Wait-InlineResult 'floating launcher' {
                [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
                    Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*' } | Select-Object -First 1
            }
            Invoke-TestLauncher $badge
            Invoke-WritingControl 'OpenWritingTools'
            if ($Standalone) { Invoke-WritingControl 'FreeDraftButton' }
            else { Invoke-WritingControl 'LauncherDraftButton' }
        } elseif ($Shortcut) {
            Add-Type -AssemblyName System.Windows.Forms
            if (!$field.Current.HasKeyboardFocus -or [InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) {
                throw 'The synthetic editor lost focus before the shortcut.'
            }
            [System.Windows.Forms.SendKeys]::SendWait('^+{F9}')
            Write-Output 'Invoked Draft or rewrite in the synthetic editor'
        } elseif ($InvokeDot) {
            Invoke-WritingControl 'ExternalWritingDot'
        } else {
            $dot = Get-WritingControl 'ExternalWritingDot'
            $rect = $dot.Current.BoundingRectangle
            $p = New-Object InlineProbe+Point
            $p.X = $rect.X + $rect.Width / 2
            $p.Y = $rect.Y + $rect.Height / 2
            $dotHandle = [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($p),2)
            [InlineProbe]::Hover($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y)
            Start-Sleep -Milliseconds 300
            $outer = New-Object InlineProbe+Point
            $outer.X = $p.X + [Math]::Round($rect.Width * 0.32)
            $outer.Y = $p.Y
            if ([InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($outer),2) -ne $dotHandle) {
                throw 'The writing dot did not expand to the pencil.'
            }
            if (!$field.Current.HasKeyboardFocus) { throw 'Hover stole focus.' }
            [InlineProbe]::Move($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y, $true)
        }
    }
    $prompt = Get-WritingControl 'WritingPrompt'
    if ($SimulatedProvider) {
        Invoke-WritingControl 'WritingIdeas'
        Wait-InlineResult 'AI starter' { (Get-WritingControl 'WritingStarter0').Current.Name -eq 'Create a brief' } | Out-Null
        $failures = [ordered]@{timeout='timed out';rate_limited='limit was reached';chatgpt_sign_in='Check your account'
            sensitive_passage='sensitive details';stale_result='get a draft'}
        foreach ($key in $failures.Keys) {
            Set-Value $prompt $key
            Invoke-WritingControl 'WritingGenerate'
            Wait-InlineResult "handled $key" { (Get-WritingControl 'WritingStatus').Current.Name -like "*$($failures[$key])*" } | Out-Null
            if ((Get-Value $prompt) -ne $key -or (Find-WritingControl 'WritingInsert')) { throw 'Failed request changed the prompt or allowed insertion.' }
        }
        Write-Output 'PASS timeout, service limit, authentication, sensitive content and mismatched response recovery'
        Set-Value $prompt 'delay'
        Invoke-WritingControl 'WritingGenerate'
        Invoke-WritingControl 'WritingStop'
        Set-Value $prompt 'a reading app'
        Invoke-WritingControl 'WritingGenerate'
        $preview = Get-WritingControl 'WritingPreview'
        Wait-InlineResult 'initial generated text' { (Get-Value $preview) -eq 'Open the book and keep reading.' } | Out-Null
        Set-Value $preview 'My edited text.'
        Invoke-WritingControl 'WritingShorter'
        Wait-InlineResult 'shorter draft' { (Get-Value $preview) -eq 'Keep reading.' } | Out-Null
        Invoke-WritingControl 'WritingPrevious'
        Start-Sleep -Milliseconds 1700
        if ((Get-Value $preview) -ne 'My edited text.') { throw 'A late request or revision lost a manual edit.' }
        Set-Value (Get-WritingControl 'WritingChanges') 'Make this warmer'
        Invoke-WritingControl 'WritingRevise'
        Wait-InlineResult 'custom revision from edited text' { (Get-Value $preview) -eq 'Enjoy the book!' } | Out-Null
        Write-Output 'PASS simulated AI starters, cancellation, generating, custom revisions and restoring edits'
    } else {
        Invoke-WritingControl 'WritingStarter0'
        Wait-InlineResult 'editable starter' { (Get-Value $prompt).Length -gt 0 } | Out-Null
        $seed = Get-Value $prompt
        Invoke-WritingControl 'WritingConnect'
        Wait-InlineResult 'warning before losing draft' { (Get-WritingControl 'WritingStatus').Current.Name -like '*discard*' } | Out-Null
        if ((Get-Value $prompt) -ne $seed) { throw 'Opening Connections discarded the brief.' }
        Write-Output 'PASS opening the writing prompt and choosing an editable starter'
        Invoke-WritingControl 'WritingManual'
        $preview = Get-WritingControl 'WritingPreview'
    }
    $text = "A synthetic first line." + [Environment]::NewLine + "An edited second line."
    Set-Value $preview $text
    if ($CopyOnly -or $Standalone) {
        if ((Find-WritingControl 'WritingInsert') -or !(Find-WritingControl 'WritingCopy')) { throw 'Expected only Copy.' }
        Invoke-WritingControl 'WritingClose'
        if ((Get-Value $field) -ne '') { throw 'The copy-only app was edited.' }
        Write-Output 'PASS copy-only app can draft without inserting'
    } elseif ($Stale) {
        Set-Value $field 'Existing change'
        Start-Sleep -Milliseconds 500
        if (Find-WritingControl 'WritingInsert') { Invoke-WritingControl 'WritingInsert' }
        Start-Sleep -Milliseconds 500
        if ((Get-Value $field) -ne 'Existing change') { throw 'The stale destination was overwritten.' }
        if (!(Find-WritingControl 'WritingCopy')) { throw 'The detached draft was lost.' }
        Write-Output 'PASS stale destination refused, copy remains available'
    } else {
        Invoke-WritingControl 'WritingInsert'
        Wait-InlineResult 'exact multiline draft' { ((Get-Value $field) -replace '\r\n?', "`n") -eq ($text -replace '\r\n?', "`n") } | Out-Null
        Wait-InlineResult 'focus restored' { $field.Current.HasKeyboardFocus } | Out-Null
        if ($Desk) { Invoke-WritingControl 'UndoDraft' }
        else { [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle) }
        Wait-InlineResult 'one-step Undo' { (Get-Value $field) -eq '' } | Out-Null
        Write-Output 'PASS exact multiline insertion, focus return and single-step Undo'
    }
    if ((!$SimulatedProvider -and (Select-String -LiteralPath $trace -Pattern 'DraftRequested' -Quiet)) -or
        (Select-String -LiteralPath $trace -Pattern 'synthetic first|edited second' -Quiet)) { throw 'Unexpected request or text in trace.' }
} catch {
    if ($assistant -and !$assistant.HasExited) {
        $owned = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
        foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owned)) {
            foreach ($child in $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)) {
                $state = $child.Current
                if ($state.AutomationId -match '^(Writing|LauncherDraft|FreeDraft|OpenWriting|GuidedWriting)') {
                    "$($state.AutomationId) enabled=$($state.IsEnabled) offscreen=$($state.IsOffscreen) bounds=$($state.BoundingRectangle)" |
                        Add-Content "$folder\controls.txt"
                }
            }
        }
    }
    throw
} finally {
    if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    foreach ($proc in $fixture,$assistant) {
        if ($proc -and !$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
    }
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
}
