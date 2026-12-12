[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Payload,
    [Parameter(Mandatory)][version] $Version,
    [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2] $SigningCertificate
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')

$root = Get-Item -LiteralPath $Payload
Assert-NoLinks $root.FullName
if (-not $root.PSIsContainer -or (Test-Path -LiteralPath (Join-Path $root.FullName $installVersionMarker))) {
    throw 'Use an unpacked publish directory to create the TypeOn release manifest.'
}
$manifestPath = Join-Path $root.FullName $releaseManifestName
if (Test-Path -LiteralPath $manifestPath) { throw 'The payload already has a TypeOn release manifest.' }
Assert-TypeOnPayload $root.FullName
Assert-TypeOnSigningCertificate $SigningCertificate
if (-not $SigningCertificate.HasPrivateKey) { throw 'The signing certificate must have an accessible private key.' }

$files = @(Get-TypeOnPayloadFiles $root.FullName | Sort-Object Path | ForEach-Object {
    [ordered]@{ path = $_.Path; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
if (-not $files.Count) { throw 'The payload contains no TypeOn release files.' }
$manifest = [ordered]@{ format = $releaseManifestFormat; version = $Version.ToString(); files = $files }
$content = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Depth 4 -Compress))

Import-TypeOnCms
$cms = [Security.Cryptography.Pkcs.SignedCms]::new([Security.Cryptography.Pkcs.ContentInfo]::new($content))
$signer = [Security.Cryptography.Pkcs.CmsSigner]::new($SigningCertificate)
$signer.DigestAlgorithm = [Security.Cryptography.Oid]::new($releaseDigest)
$signer.IncludeOption = [Security.Cryptography.X509Certificates.X509IncludeOption]::EndCertOnly
$cms.ComputeSignature($signer, $true)
$encoded = $cms.Encode()
if ($encoded.Length -gt 4MB) { throw 'The signed TypeOn release manifest exceeds 4 MiB.' }
$manifestFile = [IO.File]::Open($manifestPath, [IO.FileMode]::CreateNew)
try {
    $manifestFile.Write($encoded, 0, $encoded.Length)
} finally {
    $manifestFile.Dispose()
}

[pscustomobject]@{
    Manifest = $manifestPath
    Version = $Version.ToString()
    Files = $files.Count
    PublisherCertificateSha256 = Get-TypeOnCertificateSha256 $SigningCertificate
}
