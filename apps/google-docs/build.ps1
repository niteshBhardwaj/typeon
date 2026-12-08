param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$cargoArgs = @('build', '--manifest-path', (Join-Path $repo 'engine/Cargo.toml'), '-p', 'checker-ffi',
    '--target', 'wasm32-unknown-unknown', '--release', '--locked')
if ($Offline) { $cargoArgs += '--offline' }
cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { throw 'The Google Docs checker failed to build.' }

node --check (Join-Path $PSScriptRoot 'review.mjs')
if ($LASTEXITCODE -ne 0) { throw 'The review sidebar has a syntax error.' }
node (Join-Path $PSScriptRoot 'pack.mjs')
if ($LASTEXITCODE -ne 0) { throw 'The Google Docs package failed to build.' }
