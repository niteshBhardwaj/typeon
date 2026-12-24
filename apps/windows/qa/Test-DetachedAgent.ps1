param([Parameter(Mandatory)][string]$FixtureDirectory,
      [Parameter(Mandatory)][string]$OutputDirectory,
      [ValidateSet('Preview','Accept')][string]$CheckVoiceRace)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Use-DesktopRuntime.ps1"
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
. "$PSScriptRoot/DraftProbe.ps1"
$exe = (Resolve-Path "$FixtureDirectory/bin/WritingAssistant.exe").Path
if (!(Select-String -LiteralPath "$FixtureDirectory/App.xaml.cs" -SimpleMatch 'TYPEON_QA_AGENT' -Quiet)) {
    throw 'Build the DetachedAgent fixture first.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$prior = $env:TYPEON_QA_AGENT
$priorRace = $env:TYPEON_QA_VOICE_RACE
$priorGate = $env:TYPEON_QA_VOICE_GATE
try {
    $env:TYPEON_QA_VOICE_RACE = $CheckVoiceRace
    $agents = @('Humanizer','Paraphraser')
    if (!$CheckVoiceRace) { $agents += 'ReaderReactions','Resume' }
    foreach ($kind in $agents) {
        $env:TYPEON_QA_AGENT = $kind
        $profileDir = (New-Item -ItemType Directory -Path "$folder/$kind").FullName
        $gate = Join-Path $profileDir 'release-response'
        $env:TYPEON_QA_VOICE_GATE = $gate
        $app = Start-Process $exe -WindowStyle Hidden -PassThru -ArgumentList @(
            '--qa-draft-only','--checking-off', ('"--preferences-dir=' + $profileDir + '"'))
        try {
            $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
            $root = [Windows.Automation.AutomationElement]::RootElement
            $watch = [Diagnostics.Stopwatch]::StartNew()
            do {
                if ($app.HasExited) { throw "$kind exited before opening." }
                $desk = $root.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
                    Where-Object { $_.Current.Name -like 'TypeOn *' -and !$_.Current.IsOffscreen } | Select-Object -First 1
                if ($desk) { break }
                Start-Sleep -Milliseconds 100
            } while ($watch.Elapsed.TotalSeconds -lt 20)
            if (!$desk) { throw "$kind window missing." }
            $label = if ($kind -eq 'Resume') { "Supplied r$([char]233)sum$([char]233) facts" } else { 'Draft' }
            $field = Find-ReviewItemByName $label 'RichEditBox'
            $watch.Restart()
            while (!$field.Current.HasKeyboardFocus -and $watch.Elapsed.TotalSeconds -lt 4) {
                Start-Sleep -Milliseconds 50
            }
            if ($field.Current.IsOffscreen -or !$field.Current.HasKeyboardFocus -or
                ![Windows.Automation.Automation]::Compare($field, [Windows.Automation.AutomationElement]::FocusedElement)) {
                throw "$kind did not focus its visible editor on launch."
            }
            $text = $field.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
            $unit = if ($kind -eq 'Resume') { 'Entry' } else { 'Paragraph' }
            $draft = $text.DocumentRange.GetText(-1)
            $second = $text.DocumentRange.FindText('Second', $false, $false)
            if (!$second) { throw "Missing synthetic second passage in $kind." }
            $second.Select()
            Find-ReviewItemByName "$unit 2 of 2" 'TextBlock' | Out-Null
            $preview = Find-ReviewItemByName 'Preview' 'Button'
            if ($CheckVoiceRace) {
                $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $busy = $preview
                if ($CheckVoiceRace -eq 'Accept') {
                    $busy = Find-ReviewItemByName 'Accept' 'Button'
                    $busy.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
                $watch.Restart()
                while ($busy.Current.IsEnabled -and $watch.ElapsedMilliseconds -lt 1500) {
                    Start-Sleep -Milliseconds 30
                }
                if ($busy.Current.IsEnabled) { throw 'Delayed voice request did not start.' }
                $text.DocumentRange.FindText('First', $false, $false).Select()
                Find-ReviewItemByName 'Paragraph 1 of 2' 'TextBlock' | Out-Null
                $watch.Restart()
                while (!$preview.Current.IsEnabled -and $watch.ElapsedMilliseconds -lt 1000) {
                    Start-Sleep -Milliseconds 30
                }
                if (!$preview.Current.IsEnabled) { throw "$kind still blocked by the cancelled preview." }
                $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $accept = Find-ReviewItemByName 'Accept' 'Button'
                [IO.File]::WriteAllText($gate, 'release')
                $watch.Restart()
                while (!(Test-Path "$gate.result")) {
                    if ($watch.Elapsed.TotalSeconds -gt 4) { throw 'Delayed response missing.' }
                    Start-Sleep -Milliseconds 50
                }
                if ([IO.File]::ReadAllText("$gate.result") -ne 'cancelled' -or $text.DocumentRange.GetText(-1) -cne $draft) {
                    throw "$kind did not cancel the prior $CheckVoiceRace or modified the editor."
                }
                $accept.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $expected = 'First revised note.' + $draft.Substring($draft.IndexOfAny([char[]]"`r`n"))
                $watch.Restart()
                while ($text.DocumentRange.GetText(-1) -cne $expected) {
                    if ($watch.Elapsed.TotalSeconds -gt 4) { throw "$kind did not preserve the new preview." }
                    Start-Sleep -Milliseconds 50
                }
                $desk.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
                if (!$app.WaitForExit(10000) -or $app.ExitCode) { throw "$kind failed to exit." }
                Write-Output "PASS $kind immediate retry and late $CheckVoiceRace response isolation."
                continue
            }
            $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $dismiss = Find-ReviewItemByName 'Dismiss' 'Button'
            $text.DocumentRange.FindText('First', $false, $false).Select()
            Find-ReviewItemByName "$unit 1 of 2" 'TextBlock' | Out-Null
            if ($dismiss.Current.IsEnabled -or $text.DocumentRange.GetText(-1) -cne $draft) {
                throw "$kind retained a stale review or changed the draft."
            }
            $caret = $second.Clone()
            $endpoint = [Windows.Automation.Text.TextPatternRangeEndpoint]
            $caret.MoveEndpointByRange($endpoint::Start, $second, $endpoint::End)
            # Verify the collapsed endpoints directly. GetText on a degenerate
            # RichEdit selection can crash the Windows PowerShell UIA client.
            if ($caret.CompareEndpoints($endpoint::Start, $caret, $endpoint::End) -ne 0) {
                throw 'The synthetic caret did not collapse.'
            }
            $caret.Select()
            Find-ReviewItemByName "$unit 2 of 2" 'TextBlock' | Out-Null
            $text.DocumentRange.FindText('First', $false, $false).Select()
            Find-ReviewItemByName "$unit 1 of 2" 'TextBlock' | Out-Null
            foreach ($verb in 'Next','Previous','Next') {
                $button = Find-ReviewItemByName $verb 'Button'
                $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $number = if ($verb -eq 'Next') { 2 } else { 1 }
                Find-ReviewItemByName "$unit $number of 2" 'TextBlock' | Out-Null
            }
            if ($kind -in 'Humanizer','Paraphraser') {
                $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                foreach ($verb in 'Accept','Undo') {
                    $button = Find-ReviewItemByName $verb 'Button'
                    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                    $expected = if ($verb -eq 'Undo') { $draft } else { $draft.Replace('prior to', 'before') }
                    $watch.Restart()
                    while ($text.DocumentRange.GetText(-1) -cne $expected) {
                        if ($watch.Elapsed.TotalSeconds -gt 4) { throw "$kind unexpected draft after $verb." }
                        Start-Sleep -Milliseconds 50
                    }
                }
            }
            $text.DocumentRange.Select()
            Find-ReviewItemByName "Select one $($unit.ToLowerInvariant()) to preview." 'TextBlock' | Out-Null
            if ($preview.Current.IsEnabled -or $text.DocumentRange.GetText(-1) -cne $draft) {
                throw "$kind permitted a preview across passages or changed the draft."
            }
            $desk.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
            if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw "$kind failed to exit cleanly." }
            Write-Output "PASS $kind standalone focus, scope, navigation, stale preview rejection and clean exit."
        } finally {
            if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
        }
    }
} finally {
    $env:TYPEON_QA_AGENT = $prior
    $env:TYPEON_QA_VOICE_RACE = $priorRace
    $env:TYPEON_QA_VOICE_GATE = $priorGate
}
