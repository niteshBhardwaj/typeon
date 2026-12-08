param([string]$Destination = (Join-Path $PSScriptRoot 'model'))
$ErrorActionPreference = 'Stop'
$assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'model-assets.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
foreach ($asset in $assets.sha256.PSObject.Properties) {
    $file = Join-Path $Destination $asset.Name
    if ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $asset.Value) {
        continue
    }
    $download = "$file.download"
    Invoke-WebRequest -Uri "$($assets.origin)/$($assets.folder)/$($asset.Name)" -OutFile $download
    if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $asset.Value) {
        throw "The downloaded detector asset $($asset.Name) has an unexpected SHA-256."
    }
    Move-Item -LiteralPath $download -Destination $file -Force
}
foreach ($name in @('LICENSE', 'NOTICE')) {
    Invoke-WebRequest -Uri "$($assets.origin)/$name" -OutFile (Join-Path $Destination $name)
}
Write-Output (Resolve-Path -LiteralPath $Destination).Path
