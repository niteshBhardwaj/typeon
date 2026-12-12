param(
    [switch]$Offline,
    [uri]$WebOrigin = 'https://localhost:43111'
)
$ErrorActionPreference = 'Stop'
if (!$WebOrigin.IsAbsoluteUri -or $WebOrigin.Scheme -ne 'https' -or $WebOrigin.UserInfo -or
    $WebOrigin.AbsolutePath -ne '/' -or $WebOrigin.Query -or $WebOrigin.Fragment) {
    throw 'WebOrigin must be an HTTPS origin, optionally with a port.'
}
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$manifest = Join-Path $repo 'engine/Cargo.toml'
$output = Join-Path $PSScriptRoot 'dist'
$cargoArgs = @('build', '--manifest-path', $manifest, '-p', 'checker-ffi', '--target', 'wasm32-unknown-unknown', '--release', '--locked')
if ($Offline) { $cargoArgs += '--offline' }
cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { throw 'The Word checker failed to build.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'engine/target/wasm32-unknown-unknown/release/writing_engine.wasm') -Destination $output -Force
Copy-Item -LiteralPath (Join-Path $repo 'engine/crates/checker/lexicon/scowl-license.txt') -Destination $output -Force
foreach ($file in @('taskpane.html','taskpane.css','taskpane.mjs','review.mjs','word-adapter.mjs','authorship.mjs','authorship-pane.mjs',
        'authorship-report.mjs','report-pane.mjs','report-client.mjs','report-view.mjs','report.html','report-recipient.mjs',
        'managed-authorship.mjs',
        'source-match-pane.mjs','source-matches.mjs','source-match-worker.mjs',
        'ai-text-pane.mjs','guide-pane.mjs','knowledge-pane.mjs','sensitivity.mjs',
        'checker.mjs','checker-worker.mjs','icon.png')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output -Force
}

Add-Content -LiteralPath (Join-Path $output 'taskpane.css') -Value (Get-Content (Join-Path $repo 'shared/review.css') -Raw) -Encoding utf8
$officeManifest = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'manifest.xml') -Raw)
$officeNamespace = $officeManifest.DocumentElement.NamespaceURI
$officeManifest.GetElementsByTagName('SourceLocation', $officeNamespace)[0].SetAttribute('DefaultValue', [uri]::new($WebOrigin, 'taskpane.html').AbsoluteUri)
$officeManifest.GetElementsByTagName('IconUrl', $officeNamespace)[0].SetAttribute('DefaultValue', [uri]::new($WebOrigin, 'icon.png').AbsoluteUri)
$officeManifest.Save((Join-Path $output 'manifest.web.xml'))
Write-Output (Join-Path $output 'manifest.web.xml')
