param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$cargoArgs = @('build','--manifest-path',(Join-Path $repo 'engine/Cargo.toml'),'-p','checker-ffi','--target','wasm32-unknown-unknown','--release','--locked')
if ($Offline) { $cargoArgs += '--offline' }
cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { throw 'The browser checker failed to build.' }

foreach ($browser in 'chromium','firefox') {
    $out = Join-Path $PSScriptRoot "dist/$browser"
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    foreach ($file in 'policy.js','content.js','background.mjs','popup.html','popup.mjs','popup.css','marks.css','sites.mjs','managed-policy.json') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $out -Force
    }
    Copy-Item -LiteralPath (Join-Path $repo 'apps/word/checker.mjs') -Destination $out -Force
    Copy-Item -LiteralPath (Join-Path $repo 'engine/target/wasm32-unknown-unknown/release/writing_engine.wasm') -Destination $out -Force
    Copy-Item -LiteralPath (Join-Path $repo 'engine/crates/checker/lexicon/scowl-license.txt') -Destination $out -Force
    Add-Content -LiteralPath (Join-Path $out 'popup.css') -Value (Get-Content (Join-Path $repo 'shared/review.css') -Raw) -Encoding utf8
    $manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'manifest.json') -Raw | ConvertFrom-Json
    if ($browser -eq 'firefox') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'typeon.svg') -Destination $out -Force
        $manifest.action | Add-Member -NotePropertyName default_area -NotePropertyValue 'navbar'
        $manifest.action | Add-Member -NotePropertyName default_icon -NotePropertyValue 'typeon.svg'
        $manifest | Add-Member -NotePropertyName icons -NotePropertyValue @{ '48'='typeon.svg'; '96'='typeon.svg' }
        $manifest.background = [pscustomobject]@{ scripts=@('background.mjs'); type='module' }
        $manifest.PSObject.Properties.Remove('storage')
        $manifest | Add-Member -NotePropertyName commands -NotePropertyValue @{
            '_execute_action' = @{ suggested_key = @{ default = 'Alt+Shift+Y' } }
        }
        $manifest | Add-Member -NotePropertyName browser_specific_settings -NotePropertyValue @{
            gecko=@{id='companion@typeon.local';strict_min_version='140.0';data_collection_permissions=@{required=@('none')}}
        }
    }
    $manifest | ConvertTo-Json -Depth 10 | ForEach-Object { [IO.File]::WriteAllText((Join-Path $out 'manifest.json'), $_) }
    Write-Output $out
}
