#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Payload,
    [version] $Version,
    [ValidatePattern('^[0-9a-fA-F]{40}$')][string] $SourceCommit,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string] $PublisherCertificateSha256,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string] $CodeSignerSha256,
    [string] $DeploymentScripts
)

# Run from a trusted checkout. Never dot-source scripts from the candidate.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')
$checks = [Collections.Generic.List[object]]::new()
function Test-ReleaseCondition([string] $CheckLabel, [scriptblock] $Check) {
    try {
        $detail = (& $Check) -join ' '
        $checks.Add([ordered]@{ check=$CheckLabel; passed=$true; detail=$detail })
    } catch {
        $checks.Add([ordered]@{ check=$CheckLabel; passed=$false; detail=$_.Exception.Message })
    }
}

function Test-ReleaseSignature([string] $File) {
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode') {
        throw "Expected a valid embedded Windows signature. Status $($signature.Status)."
    }
    if (!$CodeSignerSha256 -or (Get-TypeOnCertificateSha256 $signature.SignerCertificate) -ne $CodeSignerSha256) {
        throw 'Code signer does not match the independently supplied certificate SHA-256.'
    }
    if (!$signature.TimeStamperCertificate) { throw 'Missing signing timestamp.' }
    'Windows signature, approved signer and timestamp present.'
}

$root = (Get-Item -LiteralPath $Payload -Force).FullName
Assert-NoLinks $root
if (!(Test-Path -LiteralPath $root -PathType Container)) { throw 'Use the unpacked application directory.' }
Test-ReleaseCondition 'Desktop runtime and assets' {
    Assert-TypeOnPayload $root
    'Required runtime files and XAML found.'
}
Test-ReleaseCondition 'Native imports' {
    & "$PSScriptRoot/Test-TypeOnEngine.ps1" -Payload $root
}
Test-ReleaseCondition 'Distribution contents' {
    $unwanted = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | Where-Object {
        $_.Name -eq $installVersionMarker -or $_.Name -match '(\.pdb$|^WritingAssistant\.TestEditor\.|^Test-.*\.ps1$|\.(pfx|p12|key|dpapi)$|^\.env($|\.))'
    })
    if ($unwanted.Count) { throw "Separate internal files before signing: $($unwanted.Name -join ', ')" }
    'No install marker, test editor, test scripts, debug symbols or known private key/profile file types found.'
}
Test-ReleaseCondition 'Product identity' {
    if (!$Version -or $Version.Build -lt 0 -or $Version.Revision -ge 0 -or !$SourceCommit) {
        throw 'Provide an approved major.minor.patch Version and full SourceCommit.'
    }
    $expected = "$Version+$SourceCommit"
    foreach ($name in 'WritingAssistant.exe','WritingAssistant.dll','WritingAssistant.Engine.dll',
        'WritingAssistant.Badge.dll','WritingAssistant.Focus.dll','TypeOn.Preferences.dll') {
        $actual = (Get-Item -LiteralPath (Join-Path $root $name)).VersionInfo.ProductVersion
        if ($actual -ne $expected) { throw "$name reports $actual. Expected $expected." }
    }
    $expected
}
Test-ReleaseCondition 'Pinned release inventory' {
    if (!(Test-Path -LiteralPath (Join-Path $root $releaseManifestName) -PathType Leaf)) { throw 'Missing TypeOn.release.p7m.' }
    if (!$Version -or !$PublisherCertificateSha256) { throw 'Provide Version and PublisherCertificateSha256.' }
    Assert-TypeOnRelease $root $Version $PublisherCertificateSha256
    'Pinned CMS manifest, version and file hashes verified.'
}
foreach ($name in 'WritingAssistant.exe','WritingAssistant.dll','WritingAssistant.Engine.dll','WritingAssistant.Focus.dll',
    'WritingAssistant.Badge.dll','TypeOn.Preferences.dll','writing_engine.dll') {
    Test-ReleaseCondition "Product signature / $name" { Test-ReleaseSignature (Join-Path $root $name) }
}
$expectedScripts = 'Deploy-TypeOn.ps1','ReleaseManifest.ps1'
$scripts = $null
if ($DeploymentScripts) {
    $scripts = (Get-Item -LiteralPath $DeploymentScripts -Force).FullName
    Assert-NoLinks $scripts
}
Test-ReleaseCondition 'Deployment directory' {
    if (!$scripts -or !(Test-Path -LiteralPath $scripts -PathType Container)) {
        throw 'Supply a separate directory with the signed distribution scripts.'
    }
    if ($scripts -eq $root -or $scripts.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep deployment scripts outside the application payload.'
    }
    $items = @(Get-ChildItem -LiteralPath $scripts -Force)
    if ($items.Count -ne $expectedScripts.Count -or
        ($items | Where-Object { $_.PSIsContainer -or $_.Name -cnotin $expectedScripts })) {
        throw 'Ship only Deploy-TypeOn.ps1 and ReleaseManifest.ps1 in the scripts directory.'
    }
    'Exactly the two expected deployment scripts found.'
}
foreach ($name in $expectedScripts) {
    Test-ReleaseCondition "Deployment signature / $name" {
        if (!$scripts) { throw 'Missing deployment scripts directory.' }
        Test-ReleaseSignature (Join-Path $scripts $name)
    }
}
$failed = @($checks | Where-Object { !$_.passed }).Count
[ordered]@{
    schema = 1
    checkedUtc = [datetime]::UtcNow.ToString('o')
    artifactChecksPassed = $failed -eq 0
    failedChecks = $failed
    checks = $checks
} | ConvertTo-Json -Depth 5
if ($failed) { exit 1 }
exit 0
