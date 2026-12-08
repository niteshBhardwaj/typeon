#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Position=0)]
    [ValidateSet('Next','Status','Show','Run','Finish','Block','Skip')]
    [string]$Action = 'Next',
    [string]$Id,
    [string]$Evidence,
    [string]$Reason,
    [string]$ProjectRoot,
    [string]$StateDir = (Join-Path $PSScriptRoot '.workflow')
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$stateDirPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StateDir)
$stateFile = Join-Path $stateDirPath 'progress.json'
$encoding = New-Object System.Text.UTF8Encoding($false)

function Get-PlanTasks {
    $seen = @{}
    $lines = Get-Content -LiteralPath (Join-Path $PSScriptRoot '09-execution-workflow.md') -Encoding UTF8
    foreach ($line in $lines) {
        if ($line -notmatch '^\| TASK-') { continue }
        $cells = @($line.Trim('|').Split('|') | ForEach-Object { $_.Trim() })
        if ($cells.Count -ne 8) { throw "Expected eight cells: $line" }
        $key = $cells[0]
        if ($key -notmatch '^TASK-[0-9]{2}$' -or $seen.ContainsKey($key)) { throw "Invalid or duplicate task ID: $key" }
        $after = @($cells[2] -split '\s+' | Where-Object { $_ -ne '-' })
        foreach ($parent in $after) {
            if (-not $seen.ContainsKey($parent)) { throw "$key depends on an unknown or later task: $parent" }
        }
        if ($cells[4] -notin @('scope','tools','rust','windows','both','manual')) { throw "Unknown check for $key" }
        $seen[$key] = $true
        [pscustomobject]@{
            Id=$key; Title=$cells[1]; After=$after; Owner=$cells[3]; Check=$cells[4]
            Features=@($cells[5] -split '\s+' | Where-Object { $_ -ne '-' })
            Work=$cells[6]; Acceptance=$cells[7]
        }
    }
}

function Get-Baseline {
    $inventory = Get-Content -LiteralPath (Join-Path $PSScriptRoot '07-feature-inventory.md') -Raw -Encoding UTF8
    $features = @([regex]::Matches($inventory, '(?m)^- \[[ xX]\].*?\*\*([A-Z]\d{2}) ') | ForEach-Object { $_.Groups[1].Value })
    $owned = @($tasks | ForEach-Object { $_.Features } | Sort-Object -Unique)
    if (-not $features.Count -or @($features | Sort-Object -Unique).Count -ne $features.Count) { throw 'Missing or duplicate inventory entries.' }
    $difference = @(Compare-Object ($features | Sort-Object) $owned)
    if ($difference.Count) { throw "Feature ownership mismatch: $($difference.InputObject -join ', ')" }

    $matrix = Get-Content -LiteralPath (Join-Path $PSScriptRoot '08-windows-test-matrix.md') -Encoding UTF8
    $assignmentRows = @{}
    $surfaceSet = @{}
    $checks = @{}
    $columns = @()
    foreach ($line in $matrix) {
        if ($line -match '^\| Feature \|') {
            $cols = @($line.Trim('|').Split('|') | ForEach-Object { $_.Trim() })
            $columns = @($cols | Select-Object -Skip 1)
            foreach ($col in $columns) { $surfaceSet[$col] = $true }
        } elseif ($line -match '^\| \[([A-Z]\d{2})\]') {
            $featureId = $matches[1]
            $values = @($line.Trim('|').Split('|') | Select-Object -Skip 1 | ForEach-Object { $_.Trim() })
            if ($values.Count -ne $columns.Count) { throw "Incorrect matrix width for $featureId" }
            for ($i=0; $i -lt $values.Count; $i++) {
                $value = $values[$i]
                if ($value -eq [string][char]0x2014) { continue }
                if ($value -notin @('T','P','N')) { throw "Unexpected assignment '$value' for $featureId" }
                $pair = "$featureId/$($columns[$i])"
                if ($checks.ContainsKey($pair)) { throw "Duplicate matrix assignment: $pair" }
                $checks[$pair] = $true
                $assignmentRows[$featureId] = $true
            }
        }
    }
    if (-not $assignmentRows.Count -or @(Compare-Object ($features | Sort-Object) ($assignmentRows.Keys | Sort-Object)).Count) {
        throw 'Host assignments and feature inventory differ.'
    }
    [pscustomobject]@{ CheckedUtc=[datetime]::UtcNow.ToString('o'); Tasks=$tasks.Count; Features=$features.Count; Surfaces=$surfaceSet.Count; HostAssignments=$checks.Count }
}

function Save-Progress {
    $json = @{ Version=1; Tasks=$entries } | ConvertTo-Json -Depth 7
    $tmp = Join-Path $stateDirPath ("progress-" + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($tmp,$json,$encoding)
        if ([IO.File]::Exists($stateFile)) {
            [IO.File]::Replace($tmp,$stateFile,(Join-Path $stateDirPath 'progress.previous.json'))
        } else { [IO.File]::Move($tmp,$stateFile) }
    } finally {
        if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
    }
}

function Get-TaskState($Task) {
    if ($entries.ContainsKey($Task.Id)) { return $entries[$Task.Id].Status }
    foreach ($dep in $Task.After) {
        if (-not $entries.ContainsKey($dep) -or $entries[$dep].Status -ne 'Done') { return 'Waiting' }
    }
    return 'Ready'
}

function Show-Task($Task) {
    $state = Get-TaskState $Task
    Write-Output "$($Task.Id) [$state] $($Task.Title)"
    Write-Output "Owner: $($Task.Owner) | Check: $($Task.Check) | Requires: $($Task.After -join ' ')"
    if ($Task.Features.Count) { Write-Output "Inventory: $($Task.Features -join ' ')" }
    Write-Output "Work: $($Task.Work)"
    Write-Output "Finish: $($Task.Acceptance)"
    if ($state -eq 'Blocked') { Write-Output "Blocker: $($entries[$Task.Id].Reason)" }
    if ($state -eq 'Skipped') { Write-Output "Scope: $($entries[$Task.Id].Reason)" }
    if ($state -eq 'Done') { Write-Output "Evidence: $($entries[$Task.Id].Evidence)" }
}

function Invoke-Checked([string]$Name, [string[]]$Arguments) {
    $tool = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $tool) { throw "$Name was not found on PATH. The task remains open." }
    $result = & $tool.Source @Arguments
    $code = $LASTEXITCODE
    $result | ForEach-Object { Write-Host $_ }
    if ($code -ne 0) { throw "$Name exited with code $code. The task remains open." }
    if ($Name -eq 'dotnet' -and $Arguments[0] -eq '--list-sdks' -and -not ($result -match '^\d+\.\d+\.\d+')) {
        throw 'dotnet is installed, but no .NET SDK is available.'
    }
}

function Invoke-ProductCheck([string]$Kind) {
    if ($Kind -eq 'manual') { return }
    if ($Kind -eq 'tools') {
        Invoke-Checked dotnet @('--list-sdks')
        Invoke-Checked cargo @('--version')
        Invoke-Checked rustc @('--version')
        return
    }
    if (-not $ProjectRoot -or -not (Test-Path -LiteralPath $ProjectRoot -PathType Container)) { throw 'Pass -ProjectRoot pointing to the application repository.' }
    Push-Location -LiteralPath $ProjectRoot
    try {
        if ($Kind -in @('rust','both')) {
            $manifest = 'engine/Cargo.toml'
            if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw "Missing $manifest in -ProjectRoot." }
            Invoke-Checked cargo @('test','--manifest-path',$manifest,'--workspace')
            if ($Kind -eq 'both') { Invoke-Checked cargo @('build','--manifest-path',$manifest,'-p','checker-ffi','--release') }
        }
        if ($Kind -in @('windows','both')) {
            $solutions = @(Get-ChildItem -LiteralPath 'apps/windows' -File | Where-Object { $_.Extension -in @('.sln','.slnx') })
            if ($solutions.Count -ne 1) { throw 'Expected one Windows solution in apps/windows.' }
            Invoke-Checked dotnet @('build',$solutions[0].FullName,'--configuration','Release')
            $results = Join-Path $stateDirPath ('tests-' + [guid]::NewGuid().ToString('N'))
            [void][IO.Directory]::CreateDirectory($results)
            Invoke-Checked dotnet @('test',$solutions[0].FullName,'--configuration','Release','--no-build','--logger','trx','--results-directory',$results)
            $passed = 0
            foreach ($file in @(Get-ChildItem -LiteralPath $results -Filter '*.trx' -File -Recurse)) {
                $report = [xml][IO.File]::ReadAllText($file.FullName)
                $counters = $report.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
                if ($null -eq $counters -or [int]$counters.GetAttribute('failed') -gt 0) {
                    throw "Invalid or failing test report: $($file.FullName)"
                }
                $passed += [int]$counters.GetAttribute('passed')
            }
            if ($passed -eq 0) { throw "No passing .NET tests were recorded. Check test discovery and the reports in $results." }
        }
    } finally { Pop-Location }
}

function Close-Task($Task,[string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'Provide an existing evidence file using -Evidence.' }
    $proof = Get-Item -LiteralPath $Path
    if ($proof.Length -eq 0) { throw 'The evidence file is empty.' }
    $entries[$Task.Id] = [pscustomobject]@{
        Status='Done'; UpdatedUtc=[datetime]::UtcNow.ToString('o')
        Evidence=$proof.FullName; SHA256=(Get-FileHash -LiteralPath $proof.FullName -Algorithm SHA256).Hash
    }
    Save-Progress
    Show-Task $Task
}

$tasks = @(Get-PlanTasks)
if (-not $tasks.Count) { throw 'No executable task rows found.' }
$taskById = @{}
foreach ($task in $tasks) { $taskById[$task.Id] = $task }
if ($Id -and -not $taskById.ContainsKey($Id)) { throw "Unknown task: $Id" }
if ($Action -in @('Show','Finish','Block','Skip') -and -not $Id) { throw "$Action requires -Id." }
if ($Action -in @('Status','Next') -and $Id) { throw "Use Show -Id for a specific task." }
$lock = $null
try {
    if ($Action -in @('Run','Finish','Block','Skip')) {
        [void][IO.Directory]::CreateDirectory($stateDirPath)
        try {
            $lock = [IO.File]::Open((Join-Path $stateDirPath 'workflow.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        } catch [IO.IOException] { throw 'Cannot lock this workflow state. If another update is running, retry when it finishes.' }
    }
    $entries = @{}
    if ([IO.File]::Exists($stateFile)) {
        $saved = [IO.File]::ReadAllText($stateFile,$encoding) | ConvertFrom-Json
        if ($saved.Version -ne 1 -or $null -eq $saved.Tasks) { throw 'Unsupported workflow state.' }
        foreach ($p in $saved.Tasks.PSObject.Properties) {
            if (-not $taskById.ContainsKey($p.Name) -or $p.Value.Status -notin @('Active','Blocked','Done','Skipped')) { throw "State and task plan disagree at $($p.Name)." }
            $entries[$p.Name] = $p.Value
        }
    }
    if ($Action -eq 'Status') {
        foreach ($task in $tasks) { Write-Output ('{0}  {1,-8}  {2}' -f $task.Id,(Get-TaskState $task),$task.Title) }
        return
    }
    $selected = if ($Id) { $taskById[$Id] } else {
        $open = $tasks | Where-Object { (Get-TaskState $_) -eq 'Active' } | Select-Object -First 1
        if ($open) { $open } else { $tasks | Where-Object { (Get-TaskState $_) -eq 'Ready' } | Select-Object -First 1 }
    }
    if (-not $selected) {
        if (@($tasks | Where-Object { (Get-TaskState $_) -notin @('Done','Skipped') }).Count) { Write-Output 'No ready work. Use Status to review blocked tasks.' }
        else { Write-Output 'All in-scope workflow tasks are complete.' }
        return
    }
    if ($Action -in @('Next','Show')) { Show-Task $selected; return }
    $current = Get-TaskState $selected
    if ($current -eq 'Done') { Show-Task $selected; return }
    if ($Action -eq 'Skip') {
        if ([string]::IsNullOrWhiteSpace($Reason)) { throw 'Skip requires -Reason.' }
        $entries[$selected.Id] = [pscustomobject]@{ Status='Skipped'; UpdatedUtc=[datetime]::UtcNow.ToString('o'); Reason=$Reason }
        Save-Progress
        Show-Task $selected
        return
    }
    if ($current -eq 'Skipped') { Show-Task $selected; return }
    $pending = @($selected.After | Where-Object { -not $entries.ContainsKey($_) -or $entries[$_].Status -ne 'Done' })
    if ($pending.Count) { throw "Complete these prerequisites first: $($pending -join ', ')" }
    if ($Action -eq 'Block') {
        if ([string]::IsNullOrWhiteSpace($Reason)) { throw 'Block requires -Reason.' }
        $entries[$selected.Id] = [pscustomobject]@{ Status='Blocked'; UpdatedUtc=[datetime]::UtcNow.ToString('o'); Reason=$Reason }
        Save-Progress
        Show-Task $selected
        return
    }
    if ($Action -eq 'Run') {
        if ($selected.Check -eq 'scope') {
            $report = Get-Baseline
            $path = Join-Path $stateDirPath 'baseline.json'
            [IO.File]::WriteAllText($path,($report | ConvertTo-Json),$encoding)
            Close-Task $selected $path
            return
        }
        if ($current -ne 'Active') {
            $entries[$selected.Id] = [pscustomobject]@{ Status='Active'; UpdatedUtc=[datetime]::UtcNow.ToString('o') }
            Save-Progress
        }
        Show-Task $selected
        return
    }
    if ($current -ne 'Active') { throw 'Start or resume the task using Run -Id before finishing it.' }
    if (-not $Evidence -or -not (Test-Path -LiteralPath $Evidence -PathType Leaf) -or (Get-Item -LiteralPath $Evidence).Length -eq 0) {
        throw 'Finish requires an existing, nonempty evidence file.'
    }
    Invoke-ProductCheck $selected.Check
    Close-Task $selected $Evidence
} finally {
    if ($null -ne $lock) { $lock.Dispose() }
}
