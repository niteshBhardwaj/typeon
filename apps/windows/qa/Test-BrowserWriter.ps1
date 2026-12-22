param([Parameter(Mandatory)][ValidateSet('msedge','chrome')][string]$Browser,
    [Parameter(Mandatory)][ValidatePattern('^TypeOn-fixture-[a-f0-9-]{36}$')][string]$Title,
    [Parameter(Mandatory)][ValidateSet('Flow','Other','Mail')][string]$Scenario,
    [switch]$Resume, [switch]$Paste, [switch]$Outside, [switch]$Rtl, [switch]$SourceLoss, [switch]$Scroll, [switch]$Resize, [switch]$Typing,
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
    [DllImport("user32.dll")] public static extern int GetWindowLong(System.IntPtr h,int index);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(System.IntPtr window, System.IntPtr after, int x, int y, int width, int height, uint flags);
}'
$sequence = [BrowserProbe]::GetClipboardSequenceNumber()
$exe = (Resolve-Path "$PSScriptRoot/../WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe").Path
$output = (New-Item -ItemType Directory -Path "$PSScriptRoot/../../../evidence/build/$Title-$Scenario-$PID").FullName
$profilePath = (New-Item -ItemType Directory -Path "$output/profile").FullName
'{"finished":true}' | Set-Content "$profilePath/first-use.json" -Encoding ascii
$theme = if ($env:TYPEON_VERIFY_THEME -eq 'Light') { 'Light' } else { 'Dark' }
@{mode=$theme} | ConvertTo-Json | Set-Content "$profilePath/appearance.json" -Encoding ascii
$trace = "$output/focus.tsv"
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$assistant = $null
function Test-WriterEdges {
    $card = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow()).Current
    if ($card.ProcessId -ne $assistant.Id) { throw 'Writer lost foreground before edge check.' }
    $win = [InlineProbe]::GetForegroundWindow()
    if (([BrowserProbe]::GetWindowLong($win,-16) -band 0x00C00000) -or
        ([BrowserProbe]::GetWindowLong($win,-20) -band 0x100)) { throw 'Raised dialog border on writing card.' }
    $area = $card.BoundingRectangle
    $radius = [int][Math]::Round(20 * $scale)
    $patch = [Drawing.Bitmap]::new($radius, $radius)
    $graphics = [Drawing.Graphics]::FromImage($patch)
    try {
        foreach ($right in $false,$true) {
            foreach ($bottom in $false,$true) {
                $x = if ($right) { $area.Right - $radius } else { $area.Left }
                $y = if ($bottom) { $area.Bottom - $radius } else { $area.Top }
                $graphics.CopyFromScreen([int]$x,[int]$y,0,0,$patch.Size)
                $colors = @{}
                for ($i = 0; $i -lt $radius; $i++) {
                    for ($j = 0; $j -lt $radius; $j++) {
                        $u = if ($right) { $radius - 1 - $i } else { $i }
                        $v = if ($bottom) { $radius - 1 - $j } else { $j }
                        $distance = [Math]::Sqrt([Math]::Pow($radius-$i-0.5,2)+[Math]::Pow($radius-$j-0.5,2))
                        if ([Math]::Abs($distance - $radius) -le 1.5) {
                            $colors[$patch.GetPixel($u,$v).ToArgb()] = 1
                        }
                    }
                }
                # Hard regions have only two colors at the boundary. The
                # outside can be the blue page or a white fixture control.
                $cornerPixel = $patch.GetPixel([int]$right*($radius-1),[int]$bottom*($radius-1))
                if ($colors.Count -lt 8 -or $cornerPixel.ToArgb() -eq [Drawing.Color]::Black.ToArgb()) {
                    throw "Unblended writer edge at right=$right bottom=$bottom ($($colors.Count) shades, $cornerPixel)"
                }
                Write-Output "PASS rounded edge right=$right bottom=$bottom shades=$($colors.Count)"
            }
        }
    } finally { $graphics.Dispose(); $patch.Dispose() }
}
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
    if ($Scroll) {
        $initialField = $editor.Current.BoundingRectangle
        $initialDot = $dot.Current.BoundingRectangle
        foreach ($offset in -45,0,78,0,240,0) {
            if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle -or !$editor.Current.HasKeyboardFocus) {
                throw 'Scroll fixture lost keyboard focus.'
            }
            [Windows.Forms.SendKeys]::SendWait('{F8}')
            try { Wait-InlineResult 'pencil followed scroll' {
                $delta = $editor.Current.BoundingRectangle.Top - $initialField.Top
                $current = Find-WritingControl 'ExternalWritingDot'
                if ($offset -eq 240) { return !$current -and $editor.Current.IsOffscreen }
                if ($offset -eq 0) { if ($delta -ne 0) { return $false } }
                elseif ($offset -lt 0) { if ($delta -lt 30) { return $false } }
                elseif ($delta -gt -70) { return $false }
                if (!$current) { return $false }
                $now = $current.Current.BoundingRectangle
                $shift = $now.Top - $initialDot.Top + ($now.Height - $initialDot.Height) / 2
                [Math]::Abs($shift - $delta) -le 2
            } | Out-Null } catch {
                $actual = Find-WritingControl 'ExternalWritingDot'
                Write-Output "Field $initialField -> $($editor.Current.BoundingRectangle), pencil $initialDot -> $($actual.Current.BoundingRectangle)"
                throw
            }
        }
        $dot = Get-WritingControl 'ExternalWritingDot'
        Write-Output "PASS $Browser pencil followed the field through scroll and return"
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
        $scale = [InlineProbe]::GetDpiForWindow($fixture.MainWindowHandle) / 96.0
        # The intercepted fixture has a one-pixel border. Exercise a real
        # inset caret, independently of the field bounds reported by UIA.
        $inset = if ($Frames) { 37 } else { 1 }
        $line = if ($Frames) { 27 } else { 10 }
        $expectedX = if ($Rtl) { $box.Right - $inset * $scale } else { $box.Left + $inset * $scale }
        $expectedX += $(if ($Rtl) { 1 } else { -1 }) * [Math]::Round(17 * $scale)
        $dx = $center.X - $expectedX
        $expectedY = $box.Top + $line * $scale
        $dy = $center.Y - $expectedY
        if ([Math]::Abs($dx) -gt 2 -or [Math]::Abs($dy) -gt 2) {
            throw "Pencil missed the expected caret offset by ($dx,$dy) pixels. Field $box, marker $rect."
        }
        Write-Output "PASS $Browser caret offset error ($dx,$dy) pixels RTL=$Rtl"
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
            if ($Scroll -and $Scenario -eq 'Flow' -and
                ([Math]::Abs($center.X - $expectedX) -gt 2 -or [Math]::Abs($center.Y - $expectedY) -gt 2)) {
                throw "Cycle $cycle pencil moved away from caret to $($center.X),$($center.Y). Expected $expectedX,$expectedY."
            }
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
            if ($Frames -and $cycle -in 1,6) { Test-WriterEdges }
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
        $stats = [InlineProbe]::OpeningFrames($assistant.Id, $center.Y, $BottomField.IsPresent, ($theme -eq 'Dark'))
        Write-Output "PASS $Browser $theme writer opening $stats"
        Test-WriterEdges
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
        if ($Frames -and !$Paste -and !$Outside) {
            $longDraft = 'A long synthetic description with camera movement and lighting. ' * 48
            Set-Value $preview $longDraft
            Start-Sleep -Milliseconds 500
            $card = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow())
            $page = $document.Current.BoundingRectangle
            $bounds = $card.Current.BoundingRectangle
            $close = (Get-WritingControl 'WritingClose').Current.BoundingRectangle
            if ($card.Current.ProcessId -ne $assistant.Id -or (Get-Value $preview) -cne $longDraft -or
                $bounds.Top -lt $page.Top -or $bounds.Bottom -gt $page.Bottom -or
                !$page.Contains($close) -or $close.IsEmpty -or !$page.Contains($action.Current.BoundingRectangle)) {
                throw "Long preview or controls escaped browser page. Card $bounds, page $page, close $close."
            }
            Write-Output "PASS $Browser long preview and controls inside page ($bounds in $page)"
        }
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
