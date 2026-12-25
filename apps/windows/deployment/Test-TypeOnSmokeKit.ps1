#Requires -Version 5.1
# Run the generated kit in a dedicated desktop session. Use only inbox tools.
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess -or $PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run the kit with 64-bit Windows PowerShell 5.1.'
}
$exe = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'App/WritingAssistant.exe')).Path
$config = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'App/WritingAssistant.runtimeconfig.json') -Raw | ConvertFrom-Json
if ('Microsoft.WindowsDesktop.App' -notin $config.runtimeOptions.includedFrameworks.name) {
    throw 'The kit requires a self-contained Windows desktop build.'
}
if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) { throw 'Close TypeOn before running this test.' }

# Start a separate Windows PowerShell process per test. Never modify the
# host's environment or pass developer runtime locations into the probes.
function Invoke-DesktopCheck([string]$Script, [string]$Options) {
    $ps = Join-Path $PSHOME 'powershell.exe'
    $start = [Diagnostics.ProcessStartInfo]::new($ps)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $PSScriptRoot
    $start.Arguments = '-NoProfile -NonInteractive -File "{0}" -AppPath "{1}" {2}' -f (Join-Path $PSScriptRoot $Script),$exe,$Options
    $vars = $start.EnvironmentVariables
    foreach ($key in @($vars.Keys)) {
        if ($key -match '^(DOTNET_|COREHOST_|CORECLR_|COMPlus_|WINDOWSAPPRUNTIME_)') { $vars.Remove($key) }
    }
    $vars['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot;$PSHOME"
    $vars['TYPEON_QA_SELF_CONTAINED'] = '1'
    $vars['DOTNET_MULTILEVEL_LOOKUP'] = '0'
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "$Script $Options failed with exit code $($process.ExitCode)." }
    } finally { $process.Dispose() }
}

Write-Output "Windows $([Environment]::OSVersion.Version) x64, Windows PowerShell $($PSVersionTable.PSVersion)"
$assembly = Join-Path $PSScriptRoot 'App/WritingAssistant.dll'
Write-Output "Application SHA256 $((Get-FileHash -LiteralPath $assembly).Hash)"
Invoke-DesktopCheck 'Test-TrayLifecycle.ps1' '-Cycles 2 -CheckIcons'
Invoke-DesktopCheck 'Test-CompatibleApi.ps1' ''
Invoke-DesktopCheck 'Test-StartupProfile.ps1' ''
Invoke-DesktopCheck 'Test-DraftReview.ps1' '-Theme Light -CheckReopen'
Invoke-DesktopCheck 'Test-DraftReview.ps1' '-Theme Dark'
if (Test-Path -LiteralPath "$PSScriptRoot/Editor") {
    $editor = (Resolve-Path -LiteralPath "$PSScriptRoot/Editor/WritingAssistant.TestEditor.exe").Path
    $results = Join-Path $env:TEMP ("TypeOn-selection-" + [guid]::NewGuid().ToString('N'))
    Write-Output "Selection screenshots and traces in $results"
    foreach ($theme in 'Light','Dark') {
        $options = '-EditorPath "{0}" -OutputDirectory "{1}" -Theme {2} -CheckPriorityFixes -CaptureSelection -CheckOfflineAsk' -f $editor,(Join-Path $results $theme),$theme
        Invoke-DesktopCheck 'Test-InlineReview.ps1' $options
        $menu = '-EditorPath "{0}" -OutputDirectory "{1}" -Theme {2} -CheckMoreMenu -CaptureSelection' -f $editor,(Join-Path $results "More-$theme"),$theme
        Invoke-DesktopCheck 'Test-InlineReview.ps1' $menu
    }
}
Write-Output 'Passed isolated TypeOn desktop checks.'
