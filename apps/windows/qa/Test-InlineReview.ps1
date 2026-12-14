param([Parameter(Mandatory)][string]$OutputDirectory)

# Windows PowerShell 5.1. Drive only a disposable TypeOn instance and its native test editor.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances and test editors before the inline check.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$options = @('--qa-test-editor-only', ('"--preferences-dir=' + $folder + '\profile"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
$assistant = $fixture = $null
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor = New-Object InlineProbe+Point
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
try {
    $assistant = Start-Process -FilePath "$root/WritingAssistant/$runtime/WritingAssistant.exe" -WindowStyle Hidden -ArgumentList $options -PassThru
    Start-Sleep -Seconds 2
    $fixture = Start-Process -FilePath "$root/WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe" -ArgumentList '--review-fixture' -PassThru
    $field = Wait-InlineResult 'Draft A' { Find-OwnedElement $fixture 'Draft A' }
    $other = Find-OwnedElement $fixture 'Draft B'
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $neighbor = $other.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $before = $neighbor.Current.Value
    $text = [char]::ConvertFromUtf32(0x1f600) + ' I am try to fix teh app in order to go.'
    $field.SetFocus()
    $value.SetValue($text)
    $cases = [ordered]@{ 'try' = 'trying'; 'teh' = 'the'; 'in order to' = 'to' }
    $offsets = ($cases.Keys | ForEach-Object {
        $start = $text.IndexOf($_, [StringComparison]::Ordinal)
        '{0},{1}' -f $start,($start + $_.Length)
    }) -join ';'
    $minimumRevision = -1
    $index = 0
    foreach ($original in $cases.Keys) {
        $replacement = $cases[$original]
        $paint = Wait-InlineResult 'three underlines on the current draft' {
            $lines = Get-Content -LiteralPath $trace
            $analysis = $lines -match "\tAnalysisPublished\t.*\t$offsets\t" | Select-Object -Last 1
            if ($analysis) {
                $revision = [long]($analysis -split "\t")[1]
                if ($revision -gt $minimumRevision) {
                    $lines -match "\t$revision\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
                }
            }
        }
        $parts = $paint -split "\t"
        $minimumRevision = [long]$parts[1]
        $segments = $parts[6] -split ';'
        if ($segments.Count -ne 3) { throw 'Expected three distinct underline rectangles.' }
        $x,$y,$w,$h = [int[]]($segments[$index] -split ',')
        [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
        $choice = Wait-InlineResult "replacement for $original" { Find-OwnedElement $assistant "Replace with $replacement" }
        $button = if ($index -eq 1) { $choice } else { Find-OwnedElement $assistant 'Accept replacement' }
        if (!$button) { throw 'The inline popup has no editable replacement.' }
        Invoke-TestButton $button
        $expected = $text.Replace($original, $replacement)
        Wait-InlineResult 'exact correction' { $value.Current.Value -ceq $expected } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or draft isolation failed.' }
        Write-Output "Passed hover, popup, replacement and one Undo for '$original'."
        $index++
    }
    $start = $text.IndexOf('I am', [StringComparison]::Ordinal)
    $improved = 'I am trying to fix the app to go.'
    $actions = [ordered]@{
        Improve = $improved
        Proofread = 'I am trying to fix the app in order to go.'
        Shorten = 'I am try to fix teh app to go.'
    }
    foreach ($action in $actions.Keys) {
        $expected = $actions[$action]
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        Invoke-LocalSelectionAction $action
        Wait-InlineResult "exact $action preview" {
            $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
            if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $expected }
        } | Out-Null
        Invoke-TestButton (Wait-InlineResult 'Accept selection' { Find-OwnedElement $assistant 'Accept' })
        Wait-InlineResult 'updated selection only' { $value.Current.Value -ceq ($text.Substring(0, $start) + $expected) } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Selection Undo or draft isolation failed.' }
        Write-Output "Passed selection arrow, $action, exact preview, replacement, preserved prefix and one Undo."
    }

    # With a caret and no selection the launcher should preview the full paragraph.
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $start)
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $launcher = Wait-InlineResult 'the launcher with three suggestions' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } | Select-Object -First 1
    }
    Invoke-TestLauncher $launcher
    Invoke-PanelButton 'Improve writing'
    Invoke-PanelButton 'Preview local fixes'
    $full = $text.Substring(0, $start) + $improved
    Wait-InlineResult 'full paragraph preview' {
        $preview = Find-OwnedElement $assistant 'Suggested rewrite' -Edit
        if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $full }
    } | Out-Null
    Invoke-PanelButton 'Accept'
    Wait-InlineResult 'updated paragraph' { $value.Current.Value -ceq $full } | Out-Null
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Paragraph Undo or draft isolation failed.' }
    Write-Output 'Passed launcher, Improve writing, full paragraph preview, replacement and one Undo.'
    Wait-InlineResult 'paragraph application in the trace' {
        Select-String -LiteralPath $trace -Pattern '\tImproveWritingApplied\t' -Quiet
    } | Out-Null
    Wait-InlineResult 'launcher restored after paragraph acceptance and Undo' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } |
            Select-Object -First 1
    } | Out-Null
    Write-Output 'Passed launcher recovery after paragraph acceptance and Undo.'
    $lines = Get-Content -LiteralPath $trace
    $events = @{
        ReviewAcceptDispatched = 3; ReviewApplied = 3; ImproveWritingApplied = 1
        SelectionImproveApplied = 1; SelectionProofreadApplied = 1; SelectionShortenApplied = 1
    }
    foreach ($eventName in $events.Keys) {
        if (@($lines -match ("\t" + $eventName + "\t")).Count -ne $events[$eventName]) {
            throw "Unexpected event count for $eventName."
        }
    }
    foreach ($line in $lines -match '\tReadAttempt\t') {
        if (($line -split "\t")[3] -ne $fixture.Id) { throw 'A read targeted a process outside the fixture.' }
    }
} finally {
    if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    if ($dpi -ne [IntPtr]::Zero) { [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi) }
    foreach ($process in $fixture,$assistant) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
}
