param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$TestDirectory,
    [Parameter(Mandatory)][ValidateSet('Create','Upgrade','Recover')][string]$Stage
)

# All three runs use one disposable profile and UI Automation, without global keystrokes.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'DraftProbe.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$exe = (Resolve-Path -LiteralPath $AppPath).Path
if ($Stage -eq 'Create') {
    $folder = (New-Item -ItemType Directory -Path $TestDirectory).FullName
    $null = New-Item -ItemType Directory -Path (Join-Path $folder 'profile')
    Set-Content -LiteralPath (Join-Path $folder 'profile/first-use.json') -Value '{"finished":true}' -Encoding ascii
    Set-Content -LiteralPath (Join-Path $folder 'stage.txt') -Value 'Initial' -Encoding ascii
} else {
    $folder = (Resolve-Path -LiteralPath $TestDirectory).Path
    $expected = if ($Stage -eq 'Upgrade') { 'Create' } else { 'Upgrade' }
    if ((Get-Content -LiteralPath (Join-Path $folder 'stage.txt') -Raw).Trim() -cne $expected) {
        throw 'Expected a completed earlier continuity test stage.'
    }
}
$profilePath = Join-Path $folder 'profile'
$title = 'Release continuity'
$original = "Review $([char]::ConvertFromUtf32(0x1f4dd)) the caf$([char]0xe9) order."
$revision = "$original Keep 12 crates for Thursday."
$arguments = @('--write','--qa-review-window','--qa-draft-only', ('"--preferences-dir=' + $profilePath + '"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'))
$app = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru -ArgumentList $arguments
try {
    $desk = Wait-DraftDesk $app
    Invoke-ReviewControl OpenProofread
    if ($Stage -eq 'Create') {
        Invoke-ReviewControl PopupTheme
        $dark = Find-ReviewItemByName 'Dark' 'ToggleMenuFlyoutItem'
        $dark.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ((Find-ReviewControl PopupTheme).Current.HelpText -ne 'Current theme: Dark') {
        if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'Dark theme did not persist across launches.' }
        Start-Sleep -Milliseconds 100
    }
    if ($Stage -ne 'Create') {
        Invoke-ReviewControl DraftOptions
        $open = Find-ReviewItemByName 'Open saved draft' 'MenuFlyoutItem'
        $open.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewControl PrimaryButton 'Open' | Out-Null
        Invoke-ReviewControl PrimaryButton
        Find-ReviewControl DraftName $title | Out-Null
    }
    $editor = (Find-ReviewControl Sample).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $expected = switch ($Stage) { Create { '' } Upgrade { $original } Recover { $revision } }
    if ($editor.Current.Value -cne $expected) { throw "Unexpected draft content when starting $Stage." }
    if ($Stage -ne 'Recover') {
        $editor.SetValue('It is late. do she needs help?')
        Find-ReviewControl Result '2 suggestions' | Out-Null
        Invoke-ReviewControl AcceptAllSampleSuggestions
        Find-ReviewControl Result 'No suggestions found' | Out-Null
        if ($editor.Current.Value.Trim() -cne 'It is late. Does she need help?') { throw "Installed checker failed during $Stage." }
        Invoke-ReviewControl UndoDraft
        Find-ReviewControl Result '2 suggestions' | Out-Null
        if ($editor.Current.Value.Trim() -cne 'It is late. do she needs help?') { throw "Installed Undo failed during $Stage." }
    }
    $enginePath = Join-Path (Split-Path $exe) 'writing_engine.dll'
    $loaded = [Diagnostics.Stopwatch]::StartNew()
    do {
        $app.Refresh()
        if ($enginePath -in $app.Modules.FileName) { break }
        if ($loaded.Elapsed.TotalSeconds -gt 8) { throw "Installed checker did not load during $Stage." }
        Start-Sleep -Milliseconds 100
    } while ($true)
    Write-Output "Verified app-local Rust checker during $Stage."
    if ($Stage -ne 'Recover') {
        $value = if ($Stage -eq 'Create') { $original } else { $revision }
        $editor.SetValue($value)
        Invoke-ReviewControl SaveDraftButton
        if ($Stage -eq 'Create') {
            $box = Find-ReviewItemByName 'Draft title' 'TextBox'
            $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($title)
            Invoke-ReviewControl PrimaryButton
        }
        Find-ReviewControl SaveDraftButton | Out-Null
    }
    Request-SettingsQuit
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'The draft session did not close cleanly.' }
} finally {
    if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
}

$files = @(Get-ChildItem -LiteralPath (Join-Path $profilePath 'drafts') -Filter '*.json')
if ($files.Count -ne 1) { throw 'Expected one draft with its original identity.' }
$saved = Get-Content -LiteralPath $files[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json
$count = if ($Stage -eq 'Create') { 1 } else { 2 }
if ($saved.title -cne $title -or $saved.versions.Count -ne $count -or
    $saved.versions[0].number -ne 1 -or $saved.versions[0].text -cne $original -or
    ($count -eq 2 -and ($saved.versions[1].number -ne 2 -or $saved.versions[1].text -cne $revision))) {
    throw "Draft history changed unexpectedly after $Stage."
}
$identity = Join-Path $folder 'draft-id.txt'
if ($Stage -eq 'Create') {
    Set-Content -LiteralPath $identity -Value $saved.id -Encoding ascii
} elseif ((Get-Content -LiteralPath $identity -Raw).Trim() -ne $saved.id) {
    throw 'Draft identifier changed.'
}
Set-Content -LiteralPath (Join-Path $folder 'stage.txt') -Value $Stage -Encoding ascii
Write-Output "Passed $Stage with persisted appearance, exact text and $count saved version(s)."
