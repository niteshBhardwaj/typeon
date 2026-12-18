param([Parameter(Mandatory)][string]$AppPath, [switch]$SlowTheme)

# Exercise only a disposable draft-only desk. SlowTheme requires the isolated
# fixture. Without it, deny replacement of the theme file on a normal build.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'DraftProbe.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$folder = Join-Path ([IO.Path]::GetTempPath()) ('TypeOn-theme-' + [guid]::NewGuid().ToString('N'))
$profile = New-Item -ItemType Directory -Path "$folder/profile"
$path = Join-Path $profile.FullName 'appearance.json'
[IO.File]::WriteAllText($path, '{"mode":"Light"}')
$options = @('--write','--qa-review-window','--qa-draft-only',
    ('"--preferences-dir=' + $profile.FullName + '"'), ('"--exclusions-file=' + $folder + '\exclusions.json"'))
$app = Start-Process -FilePath (Resolve-Path -LiteralPath $AppPath).Path -WindowStyle Hidden -ArgumentList $options -PassThru
$lock = $null
try {
    $desk = Wait-DraftDesk $app
    Find-ReviewControl Sample | Out-Null
    function Switch-ReviewOption([string]$key) {
        $control = Find-ReviewControl $key
        $control.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    }
    Switch-ReviewOption LiveChecking
    if (!$SlowTheme) { $lock = [IO.File]::Open($path, 'Open', 'Read', 'Read') }
    Invoke-ReviewControl PopupTheme
    $item = Find-ReviewItemByName 'Dark' 'ToggleMenuFlyoutItem'
    $item.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    if ($SlowTheme) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath "$path.entered")) {
            if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'Expected the SlowTheme fixture.' }
            Start-Sleep -Milliseconds 50
        }
        if ((Find-ReviewControl PopupTheme).Current.HelpText -ne 'Current theme: Dark') {
            throw 'Theme feedback waited for persistence.'
        }
    } else {
        Invoke-ReviewControl OpenPreferences
        $sections = Find-ReviewControl SettingsSection
        $expand = $sections.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $expand.Expand()
        $appearance = Find-ReviewItemByName 'Appearance and launcher' 'ComboBoxItem'
        $appearance.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $expand.Collapse()
        Find-ReviewControl AppearanceStatus 'TypeOn couldn' | Out-Null
        if ((Find-ReviewControl PopupTheme).Current.HelpText -ne 'Current theme: Light') {
            throw 'The failed save did not restore the persisted theme.'
        }
        $lock.Dispose()
    }
    Invoke-ReviewControl OpenPreferences
    $sections = Find-ReviewControl SettingsSection
    $expand = $sections.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    $keyboard = Find-ReviewItemByName 'Keyboard shortcuts' 'ComboBoxItem'
    $keyboard.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $expand.Collapse()
    $notepad = Find-ReviewItemByName 'Notepad review behavior' 'Microsoft.UI.Xaml.Controls.Expander'
    $notepad.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Switch-ReviewOption OpenInlineAfterJump
    Switch-ReviewOption ContinueAfterAccept
    $expand.Expand()
    $appearance = Find-ReviewItemByName 'Appearance and launcher' 'ComboBoxItem'
    $appearance.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $expand.Collapse()
    Switch-ReviewOption FloatingLauncherToggle
    Invoke-ReviewControl QuitTypeOn
    if ($SlowTheme) {
        if ($app.WaitForExit(400)) { throw 'Quit discarded the pending theme.' }
        if (([IO.File]::ReadAllText($path) | ConvertFrom-Json).mode -ne 'Light') { throw 'Unexpected early save.' }
        [IO.File]::WriteAllText("$path.release", 'release')
    }
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'The theme test did not quit cleanly.' }
    $expected = if ($SlowTheme) { 'Dark' } else { 'Light' }
    if (([IO.File]::ReadAllText($path) | ConvertFrom-Json).mode -ne $expected) { throw 'Wrong saved theme.' }
    $review = Get-Content -Raw -LiteralPath "$profile/draft-review.json" | ConvertFrom-Json
    $jump = Get-Content -Raw -LiteralPath "$profile/qa-inline-jump.json" | ConvertFrom-Json
    $launcher = Get-Content -Raw -LiteralPath "$profile/floating-launcher.json" | ConvertFrom-Json
    if ($review.live -ne $false -or $launcher.enabled -ne $false -or
        !$jump.openReplacements -or !$jump.continueAfterAccept) { throw 'A preference was lost on exit.' }
    Write-Output "Passed theme persistence and Quit with SlowTheme=$($SlowTheme.IsPresent), saved=$expected."
} finally {
    if ($lock) { $lock.Dispose() }
    if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
}
