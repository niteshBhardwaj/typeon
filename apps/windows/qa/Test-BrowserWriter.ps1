param([Parameter(Mandatory)][ValidateSet('msedge','chrome')][string]$Browser,
    [Parameter(Mandatory)][ValidatePattern('^TypeOn-fixture-[a-f0-9-]{36}$')][string]$Title,
    [Parameter(Mandatory)][ValidateSet('Flow','Other','Mail')][string]$Scenario,
    [switch]$Resume, [switch]$Paste, [switch]$Outside, [switch]$Rtl)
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
    $rect = $dot.Current.BoundingRectangle
    $center = New-Object InlineProbe+Point
    $center.X = $rect.X + $rect.Width / 2
    $center.Y = $rect.Y + $rect.Height / 2
    if ($Scenario -eq 'Flow') {
        $box = $editor.Current.BoundingRectangle
        $radius = [Math]::Ceiling([InlineProbe]::GetDpiForWindow($fixture.MainWindowHandle) / 6)
        if ($box.Width -lt 300 -or $center.Y -lt $box.Top -or $center.Y -gt $box.Bottom -or
            ($center.X + $radius -gt $box.Left -and $center.X - $radius -lt $box.Right)) {
            throw "Expanded pencil must clear the entire video line. Editor $box, marker $rect."
        }
        if (($Rtl -and $center.X -lt $box.Right) -or (!$Rtl -and $center.X -gt $box.Left)) {
            throw "Video pencil is on the wrong side of the editor. RTL=$Rtl"
        }
        Write-Output "PASS $Browser full pencil clears the video placeholder on the leading side (RTL=$Rtl)"
    }
    Wait-InlineResult 'painted marker' { Test-WritingDotPaint $center } | Out-Null
    if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) { throw 'Fixture lost focus.' }
    Wait-InlineResult 'marker accepts pointer input' {
        Select-String -LiteralPath $trace -SimpleMatch 'WritingDotHittable' -Quiet
    } | Out-Null
    [InlineProbe]::Hover($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y)
    Start-Sleep -Milliseconds 320
    [InlineProbe]::Move($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y, $true)
    Wait-InlineResult 'focused unobscured prompt' { Test-WritingPromptFront (Find-WritingControl 'WritingPrompt') } | Out-Null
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
                    [void]$saved.VerifyAndRestore($sample)
                }
                if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) { throw 'Lost test browser focus.' }
                Write-Output "PASS $Browser app confirmed paste and empty clipboard restored"
                return
            } finally { $owner.Dispose() }
        }
        if ($Outside) {
            $point = New-Object InlineProbe+Point
            $point.X = $center.X + 470 * [InlineProbe]::GetDpiForWindow($fixture.MainWindowHandle) / 96
            $point.Y = $center.Y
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
}
