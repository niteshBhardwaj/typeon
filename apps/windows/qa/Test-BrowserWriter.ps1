param([Parameter(Mandatory)][ValidateSet('msedge','chrome')][string]$Browser,
    [Parameter(Mandatory)][ValidatePattern('^TypeOn-fixture-[a-f0-9-]{36}$')][string]$Title,
    [Parameter(Mandatory)][ValidateSet('Flow','Other','Mail')][string]$Scenario,
    [switch]$Resume, [switch]$Paste, [switch]$Outside, [switch]$Rtl, [switch]$SourceLoss, [switch]$Resize, [switch]$Typing,
    [switch]$Frames, [switch]$BottomField, [switch]$Reopen)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Use-DesktopRuntime.ps1"
. "$PSScriptRoot/ReviewProbe.ps1"
. "$PSScriptRoot/WritingProbe.ps1"
Add-Type -AssemblyName System.Windows.Forms
if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) { throw 'Close TypeOn before this isolated test.' }
if ($Paste -and ($Resume -or $Scenario -ne 'Flow')) { throw 'Paste requires the isolated Flow scenario.' }
$fixture = @(Get-Process $Browser | Where-Object { $_.MainWindowTitle.StartsWith($Title) })
if ($fixture.Count -ne 1) { throw 'Expected one disposable test browser.' }
$fixture = $fixture[0]
Add-Type 'using System.Runtime.InteropServices; public static class BrowserProbe {
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(System.IntPtr window, System.IntPtr after, int x, int y, int width, int height, uint flags);
}'
$sequence = [BrowserProbe]::GetClipboardSequenceNumber()
$exe = (Resolve-Path "$PSScriptRoot/../WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe").Path
$output = (New-Item -ItemType Directory -Path "$PSScriptRoot/../../../evidence/build/$Title-$Scenario-$PID").FullName
$profilePath = (New-Item -ItemType Directory -Path "$output/profile").FullName
'{"finished":true}' | Set-Content "$profilePath/first-use.json" -Encoding ascii
$trace = "$output/focus.tsv"
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$assistant = $null
try {
    [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
    $browserRoot = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
    $scope = [Windows.Automation.TreeScope]::Descendants
    $document = $browserRoot.FindFirst($scope, [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'RootWebArea'))
    $editor = $document.FindFirst($scope, [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))
    if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) {
        $editor.SetFocus()
        Wait-InlineResult 'foreground disposable browser' {
            [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle
        } | Out-Null
    }
    $options = @(('"--preferences-dir=' + $profilePath + '"'), ('"--focus-trace=' + $trace + '"'))
    $assistant = Start-Process $exe -ArgumentList $options -WindowStyle Hidden -PassThru
    $dot = Get-WritingControl 'ExternalWritingDot'
    if ($Typing) {
        function Assert-FixtureFocus {
            if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle -or !$editor.Current.HasKeyboardFocus) {
                throw 'Disposable editor lost keyboard focus.'
            }
        }
        Assert-FixtureFocus
        [Windows.Forms.SendKeys]::SendWait('a')
        Wait-InlineResult 'typing hid empty marker' { !(Find-WritingControl 'ExternalWritingDot') } | Out-Null
        Start-Sleep -Milliseconds 500
        if (Find-WritingControl 'ExternalWritingDot') { throw 'Marker returned to populated field.' }
        Assert-FixtureFocus
        [Windows.Forms.SendKeys]::SendWait('{BACKSPACE}')
        $dot = Get-WritingControl 'ExternalWritingDot'
        Write-Output "PASS $Browser hid the marker on typing and restored it after clearing"
    }
    if ($Resize) {
        Wait-InlineResult 'marker ready before resize' {
            Select-String -LiteralPath $trace -SimpleMatch 'WritingDotHittable' -Quiet
        } | Out-Null
        $dot = Get-WritingControl 'ExternalWritingDot'
        $oldField = $editor.Current.BoundingRectangle
        $oldDot = $dot.Current.BoundingRectangle
        $bounds = $browserRoot.Current.BoundingRectangle
        if (![BrowserProbe]::SetWindowPos($fixture.MainWindowHandle, [IntPtr]::Zero, 0, 0, ($bounds.Width - 150), $bounds.Height, 6)) {
            throw 'Could not resize disposable browser.'
        }
        try { Wait-InlineResult 'pencil tracked resized field' {
            $delta = $editor.Current.BoundingRectangle.Left - $oldField.Left
            $current = Find-WritingControl 'ExternalWritingDot'
            if (!$current) { return $false }
            # Hover animates the diameter around a fixed center.
            $now = $current.Current.BoundingRectangle
            $shift = $now.Left - $oldDot.Left + ($now.Width - $oldDot.Width) / 2
            [Math]::Abs($delta) -gt 20 -and [Math]::Abs($shift - $delta) -lt 4
        } | Out-Null } catch {
            $newDot = Find-WritingControl 'ExternalWritingDot'
            Write-Output "Field $oldField -> $($editor.Current.BoundingRectangle), pencil $oldDot -> $($newDot.Current.BoundingRectangle)"
            throw
        }
        $dot = Get-WritingControl 'ExternalWritingDot'
        Write-Output "PASS $Browser pencil followed resized editor"
    }
    $rect = $dot.Current.BoundingRectangle
    $center = New-Object InlineProbe+Point
    $center.X = $rect.X + $rect.Width / 2
    $center.Y = $rect.Y + $rect.Height / 2
    if ($Scenario -eq 'Flow') {
        $box = $editor.Current.BoundingRectangle
        $radius = [Math]::Ceiling([InlineProbe]::GetDpiForWindow($fixture.MainWindowHandle) / 6)
        if ($box.Width -lt 300 -or $center.Y + $radius -gt $box.Top -or
            $center.X - $radius -lt $box.Left -or $center.X + $radius -gt $box.Right) {
            throw "Expanded pencil must clear the entire video line. Editor $box, marker $rect."
        }
        if ($Rtl -ne ($center.X -gt $box.Left + $box.Width / 2)) {
            throw "Video pencil is on the wrong side of the editor. RTL=$Rtl"
        }
        if ($Frames) {
            $leading = if ($Rtl) { $box.Right - $center.X } else { $center.X - $box.Left }
            if ($leading - $radius -lt 84 * [InlineProbe]::GetDpiForWindow($fixture.MainWindowHandle) / 96) {
                throw 'Expanded pencil overlaps the reference tile.'
            }
        }
        Write-Output "PASS $Browser full pencil clears the video placeholder on the leading side (RTL=$Rtl)"
    }
    Wait-InlineResult 'painted marker' { Test-WritingDotPaint $center } | Out-Null
    if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) { throw 'Fixture lost focus.' }
    Wait-InlineResult 'marker accepts pointer input' {
        Select-String -LiteralPath $trace -SimpleMatch 'WritingDotHittable' -Quiet
    } | Out-Null
    if ($Reopen) {
        foreach ($cycle in 1..6) {
            $rect = (Get-WritingControl 'ExternalWritingDot').Current.BoundingRectangle
            $center.X = $rect.X + $rect.Width / 2
            $center.Y = $rect.Y + $rect.Height / 2
            [InlineProbe]::Hover($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y)
            Start-Sleep -Milliseconds 1200
            $hold = @(0, 85, 220, 450, 850, 0)[$cycle - 1]
            if ($hold) {
                [InlineProbe]::HoldClick($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y, $hold)
            } else {
                [InlineProbe]::Move($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y, $true)
            }
            Wait-InlineResult 'reopened prompt' { Test-WritingPromptFront (Find-WritingControl 'WritingPrompt') } | Out-Null
            Get-WritingControl 'WritingMarkerSession' | Out-Null
            foreach ($sample in 1..8) {
                Start-Sleep -Milliseconds 180
                if (!(Test-WritingPromptFront (Find-WritingControl 'WritingPrompt'))) { throw "Lost writer in cycle $cycle" }
            }
            if ((Get-WritingControl 'WritingStarter0').Current.Name -ne 'Describe the video you want' -or
                (Get-WritingControl 'WritingStarter1').Current.Name -ne 'Give a reference or idea') { throw 'Missing starters.' }
            $close = (Get-WritingControl 'WritingClose').Current.BoundingRectangle
            $point = New-Object InlineProbe+Point
            $point.X = $close.Left + $close.Width / 2
            $point.Y = $close.Top + $close.Height / 2
            [InlineProbe]::Move($assistant.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($point), $point.X, $point.Y, $true)
            Wait-InlineResult 'X returned focus' {
                [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle -and !(Find-WritingControl 'WritingPrompt')
            } | Out-Null
            Write-Output "PASS $Browser pencil cycle $cycle (hold $hold ms) stayed focused until X"
        }
        foreach ($event in 'WritingDotClicked','DraftOpened') {
            if (@(Select-String -LiteralPath $trace -SimpleMatch $event).Count -ne 6) {
                throw "Expected exactly six $event events."
            }
        }
        if (Select-String -LiteralPath $trace -Pattern 'DraftRequested|DraftApplied|DraftEmptySourceLost|DraftActivationDenied' -Quiet) {
            throw 'Unexpected edit, loss of source or failed activation during reopen.'
        }
        $handoffs = @(Select-String -LiteralPath $trace -SimpleMatch 'DraftFocusHandoff').Count
        Write-Output "PASS six pencil sessions, $handoffs transient focus observations handled"
        return
    }
    [InlineProbe]::Hover($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y)
    Start-Sleep -Milliseconds 320
    [InlineProbe]::Move($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y, $true)
    if ($Frames) {
        $stats = [InlineProbe]::OpeningFrames($assistant.Id, $box.Top, $box.Bottom, $BottomField.IsPresent)
        Write-Output "PASS $Browser writer opening $stats"
    }
    Wait-InlineResult 'focused unobscured prompt' { Test-WritingPromptFront (Find-WritingControl 'WritingPrompt') } | Out-Null
    Get-WritingControl 'WritingMarkerSession' | Out-Null
    Write-Output "PASS $Browser writer came from the external pencil"
    if ($SourceLoss) {
        Start-Sleep -Milliseconds 1100
        [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
        Wait-InlineResult 'test browser owns Escape' {
            [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle
        } | Out-Null
        [Windows.Forms.SendKeys]::SendWait('{ESC}')
        Wait-InlineResult 'removed source dismissed empty writer' {
            !(Find-WritingControl 'WritingPrompt') -and [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle
        } | Out-Null
        if (Select-String -LiteralPath $trace -Pattern 'DraftRequested|DraftApplied' -Quiet) { throw 'Unexpected edit.' }
        Write-Output "PASS $Browser removed prompt and returned focus with no stale writer"
        return
    }
    $initial = Get-WritingControl 'WritingPrompt'
    if (!(Test-WritingPromptFront $initial) -or !$initial.Current.HasKeyboardFocus) { throw 'No keyboard ownership.' }
    [Windows.Forms.SendKeys]::SendWait('abc')
    Wait-InlineResult 'typing routed directly to TypeOn' { (Get-Value $initial) -ceq 'abc' } | Out-Null
    Set-Value $initial ''
    Write-Output "PASS $Browser immediate keyboard routing without clicking the prompt"
    $expected = @{Flow='Describe the video you want';Mail='Draft a follow-up';Other='Help me start'}
    $first = Get-WritingControl 'WritingStarter0'
    if ($first.Current.Name -ne $expected[$Scenario]) { throw "Wrong context for $Scenario" }
    if ($Scenario -eq 'Flow') {
        if ((Get-WritingControl 'WritingStarter1').Current.Name -ne 'Give a reference or idea') { throw 'Wrong second suggestion.' }
        if ((Get-WritingControl 'WritingDisclosure').Current.Name -notlike '*offline example*') { throw 'Expected offline example only.' }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $samples = 0
        do {
            Start-Sleep -Milliseconds 220
            $prompt = Find-WritingControl 'WritingPrompt'
            if (!$prompt) { throw 'Prompt disappeared after expansion.' }
            if (!$prompt.Current.HasKeyboardFocus) { throw 'Prompt lost keyboard focus after expansion.' }
            if (!(Test-WritingPromptFront $prompt)) { throw 'Foreground or prompt hit test changed.' }
            $samples++
        } while ($watch.ElapsedMilliseconds -lt 5000 -or $samples -lt 3)
        $promptBox = $prompt.Current.BoundingRectangle
        $promptCenter = $promptBox.Left + $promptBox.Width / 2
        if (($Rtl -and $promptCenter -ge $center.X) -or (!$Rtl -and $promptCenter -le $center.X)) {
            throw "Video prompt did not expand toward the editor. RTL=$Rtl"
        }
        Write-Output "PASS $Browser prompt stayed focused and unobscured for five seconds ($samples samples)"
        Invoke-WritingControl 'WritingStarter1'
        $entry = Get-WritingControl 'WritingPrompt'
        Wait-InlineResult 'focused reference' { $entry.Current.HasKeyboardFocus -and (Get-Value $entry).Contains('[your reference or idea]') } | Out-Null
        if (Find-WritingControl 'WritingPreview') { throw 'Reference starter generated without instructions.' }
        Invoke-WritingControl 'WritingBackToStarters'
        Wait-InlineResult 'cleared reference' { (Get-Value $entry) -eq '' } | Out-Null
        Invoke-WritingControl 'WritingStarter1'
        Wait-InlineResult 'reference ready' { $entry.Current.HasKeyboardFocus -and (Get-Value $entry).Contains('[your reference or idea]') } | Out-Null
        $expectedText = (Get-Value $entry).Replace('[your reference or idea]', 'x')
        if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $assistant.Id -or !$entry.Current.HasKeyboardFocus) { throw 'Lost reference focus.' }
        [Windows.Forms.SendKeys]::SendWait('x')
        Wait-InlineResult 'only the placeholder was replaced' { (Get-Value $entry) -eq $expectedText } | Out-Null
        if (Find-WritingControl 'WritingBackToStarters') { throw 'Edited reference can be discarded.' }
        if ($Resume) {
            Invoke-WritingControl 'WritingConnect'
            Wait-InlineResult 'keep confirmation' { (Get-WritingControl 'WritingConnect').Current.Name -eq 'Keep draft and continue' } | Out-Null
            Invoke-WritingControl 'WritingConnect'
            Invoke-WritingControl 'ResumeWriting'
            $restored = Get-WritingControl 'WritingPrompt'
            if ((Get-Value $restored) -ne $expectedText) { throw 'Lost the edited reference.' }
            Set-Value $restored ''
            if ((Get-WritingControl 'WritingStarter1').Current.Name -ne 'Give a reference or idea') { throw 'Lost video category.' }
            Invoke-WritingControl 'WritingStarter0'
            Get-WritingControl 'WritingPreview' | Out-Null
            if ((Find-WritingControl 'WritingInsert') -or !(Find-WritingControl 'WritingCopy')) { throw 'Restored write permission.' }
            if (Select-String -LiteralPath $trace -Pattern 'DraftRequested|DraftApplied' -Quiet) { throw 'Unexpected request or edit.' }
            Write-Output "PASS $Browser Connections preserved video mode and edited reference, copy only"
            return
        }
        Set-Value $entry ''
        Invoke-WritingControl 'WritingStarter0'
        $preview = Get-WritingControl 'WritingPreview'
        Wait-InlineResult 'focused offline preview' {
            $preview.Current.HasKeyboardFocus -and (Get-Value $preview).StartsWith('At dawn, a red paper boat')
        } | Out-Null
        $warning = Get-WritingControl 'WritingPasteWarning'
        $action = Get-WritingControl 'WritingInsert'
        if ($warning.Current.Name -notlike 'Paste may replace your clipboard*' -or
            $warning.Current.BoundingRectangle.Bottom -gt $action.Current.BoundingRectangle.Top) {
            throw 'Clipboard warning missing or clipped by Paste.'
        }
        if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $assistant.Id) { throw 'Lost preview focus.' }
        if ($Paste) {
            . "$PSScriptRoot/ClipboardProbe.ps1"
            $sample = "TypeOn fixture $Title " + [char]0x2014 + ' caf' + [char]0xe9 + ' ' + [char]::ConvertFromUtf32(0x1f3a5)
            Set-Value $preview $sample
            Wait-InlineResult 'unique fixture text' { (Get-Value $preview) -ceq $sample } | Out-Null
            $insert = Get-WritingControl 'WritingInsert'
            $owner = [Windows.Forms.Control]::new()
            try {
                $saved = [ResponseClipboard]::new($owner.Handle, $false)
                $invoke = $insert.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
                $saved.CheckUnchanged()
                try {
                    $invoke.Invoke()
                    Wait-InlineResult 'confirmed paste' {
                        Select-String -LiteralPath $trace -Pattern '\tDraftApplied\t' -Quiet
                    } | Out-Null
                } finally {
                    if (!$saved.WasRestored()) {
                        [void]$saved.VerifyAndRestore($sample)
                        throw 'The app did not restore the empty clipboard. Removed the verified test phrase.'
                    }
                }
                if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) { throw 'Lost test browser focus.' }
                Write-Output "PASS $Browser app confirmed paste and empty clipboard restored"
                return
            } finally { $owner.Dispose() }
        }
        if ($Outside) {
            $point = New-Object InlineProbe+Point
            $point.X = $box.Right - 15
            $point.Y = $box.Top + $box.Height / 2
            $hit = [InlineProbe]::WindowFromPoint($point)
            if ([InlineProbe]::GetAncestor($hit, 2) -ne $fixture.MainWindowHandle) { throw 'Test editor is covered.' }
            [InlineProbe]::Move($assistant.Id, $fixture.Id, $hit, $point.X, $point.Y, $true)
            Wait-InlineResult 'outside click dismissed the preview' { !(Find-WritingControl 'WritingPreview') } | Out-Null
        } else {
            [Windows.Forms.SendKeys]::SendWait('{ESC}')
        }
    } else {
        Invoke-WritingControl 'WritingClose'
    }
    Wait-InlineResult 'editor restored' { [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle } | Out-Null
    if (Select-String -LiteralPath $trace -Pattern 'DraftRequested|DraftApplied' -Quiet) { throw 'Unexpected request or edit.' }
    Write-Output "PASS $Browser $Scenario marker, foreground writer, automatic context and dismissal"
} finally {
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
    if ($assistant -and !$assistant.HasExited) { $assistant.Kill(); $assistant.WaitForExit(5000) | Out-Null }
    if (!$Paste) {
        if (!$sequence -or $sequence -ne [BrowserProbe]::GetClipboardSequenceNumber()) { throw 'Clipboard sequence changed or unavailable.' }
        Write-Output "PASS $Browser clipboard unchanged"
    }
}
