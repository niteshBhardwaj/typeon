param([Parameter(Mandatory)][string]$AppPath, [Parameter(Mandatory)][string]$OutputDirectory)
# All instances in this test use fresh, draft-only profiles. Never touch the normal tray process.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'DraftProbe.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
foreach ($scenario in 'normal','interrupted','existing') {
    $profile = (New-Item -ItemType Directory -Path "$folder/$scenario").FullName
    $log = "$profile/lifetime.tsv"
    if ($scenario -eq 'existing') { [IO.File]::WriteAllText($log, 'sentinel') }
    $options = @('--write','--qa-review-window','--qa-draft-only',
        ('"--preferences-dir=' + $profile + '"'), ('"--exclusions-file=' + $profile + '\exclusions.json"'),
        ('"--lifetime-log=' + $log + '"'))
    $app = Start-Process -FilePath (Resolve-Path $AppPath).Path -WindowStyle Hidden -ArgumentList $options -PassThru
    try {
        $desk = Wait-DraftDesk $app
        Find-ReviewControl Sample | Out-Null
        if ($scenario -eq 'interrupted') {
            for ($i=0; $i -lt 50 -and !(Select-String -LiteralPath $log -SimpleMatch Ready -Quiet); $i++) {
                Start-Sleep -Milliseconds 100
            }
            $app.Kill()
        } else {
            Request-SettingsQuit
        }
        if (!$app.WaitForExit(10000)) { throw 'Fixture did not shut down.' }
        if ($scenario -ne 'interrupted' -and $app.ExitCode -ne 0) { throw "Unexpected exit $($app.ExitCode)" }
        if ($scenario -eq 'existing') {
            if ([IO.File]::ReadAllText($log) -cne 'sentinel') { throw 'Existing file overwritten.' }
        } else {
            $events = foreach ($line in Get-Content -LiteralPath $log) {
                if ($line -notmatch '^[0-9T:+.\-]+\t\t([A-Za-z]+)\t\t\t\tqpc=\d+$') { throw 'Unexpected diagnostic payload.' }
                $Matches[1]
            }
            $expected = if ($scenario -eq 'normal') { 'Starting Ready Quit Closed DispatcherReturned' } else { 'Starting Ready' }
            if (($events -join ' ') -cne $expected) { throw "Unexpected lifecycle sequence: $events" }
        }
        Write-Output "PASS $scenario"
    } finally {
        if (!$app.HasExited) { $app.Kill(); [void]$app.WaitForExit(5000) }
    }
}
