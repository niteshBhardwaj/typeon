[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Install', 'Detect', 'Uninstall')]
    [string] $Action,
    [Parameter(Mandatory)]
    [ValidateSet('Machine', 'User')]
    [string] $Scope,
    [string] $Payload,
    [version] $Version,
    [ValidatePattern('\A[0-9a-fA-F]{64}\z')]
    [string] $PublisherCertificateSha256,
    [string] $UserProgramsDirectory
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')
if (-not [Environment]::Is64BitProcess) { throw 'Run deployment in 64-bit PowerShell.' }
if ($Action -eq 'Install' -and -not $PublisherCertificateSha256) {
    throw 'Install requires the approved publisher certificate SHA-256 from trusted deployment configuration.'
}
$base = if ($Scope -eq 'Machine') {
    [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
} elseif ($UserProgramsDirectory) {
    $UserProgramsDirectory
} else {
    Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Programs'
}
if ($Scope -eq 'Machine' -and $UserProgramsDirectory) { throw 'Machine deployment uses Program Files.' }
$base = [IO.Path]::GetFullPath($base)
$install = Join-Path $base 'TypeOn'
$marker = $installVersionMarker
$required = @('WritingAssistant.exe', 'WritingAssistant.dll', 'WritingAssistant.pri', 'App.xbf', 'MainWindow.xbf',
    'writing_engine.dll', 'hostfxr.dll', 'Microsoft.UI.Xaml.dll')

function Get-InstalledVersion([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return }
    $file = Join-Path $Path $marker
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "TypeOn deployment does not own $Path." }
    [version](Get-Content -LiteralPath $file -Raw).Trim()
}

function Remove-TypeOnDirectory([string] $Path) {
    $target = (Get-Item -LiteralPath $Path -Force).FullName
    if ([IO.Path]::GetDirectoryName($target) -ne $base -or
        [IO.Path]::GetFileName($target) -notmatch '^TypeOn(\.(stage|previous)-[a-f0-9]{32})?$') {
        throw "TypeOn deployment cannot remove $target."
    }
    Assert-NoLinks $target
    Remove-Item -LiteralPath $target -Recurse -Force
}

if ($Action -eq 'Detect') {
    try {
        $installed = Get-InstalledVersion $install
        if (-not $installed -or ($Version -and $installed -lt $Version)) { exit 1 }
        Assert-NoLinks $install
        foreach ($name in $required) {
            if (-not (Test-Path -LiteralPath (Join-Path $install $name) -PathType Leaf)) { exit 1 }
        }
        Write-Output "TypeOn $installed is installed ($Scope)."
        exit 0
    } catch { exit 1 }
}

if ($Scope -eq 'Machine') {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run machine deployment as an administrator or through the management service.'
    }
}

if ($Action -eq 'Uninstall' -and -not (Test-Path -LiteralPath $install)) { return }
[IO.Directory]::CreateDirectory($base) | Out-Null
$baseItem = Get-Item -LiteralPath $base -Force
for ($item = $baseItem; $item; $item = $item.Parent) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Invalid deployment parent: $($item.FullName)"
    }
}
$lock = [IO.File]::Open((Join-Path $base '.typeon-deployment.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    if (Test-Path -LiteralPath $install) { Assert-NoLinks $install }
    $installed = Get-InstalledVersion $install
    if ($Action -eq 'Uninstall') {
        if ($installed) { Remove-TypeOnDirectory $install }
        return
    }
    if (-not $Version -or -not $Payload) { throw 'Install requires a published Payload directory and Version.' }
    if ($installed -and $installed -gt $Version) { throw "TypeOn $installed is newer than $Version." }
    $source = (Get-Item -LiteralPath $Payload -Force).FullName
    Assert-NoLinks $source
    if ($source -eq $install -or $source.StartsWith($install + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $source -eq $base -or $base.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath (Join-Path $source $marker))) { throw 'Use an unpacked release as the payload.' }
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) {
            throw "Publish the complete self-contained TypeOn release. Missing $name."
        }
    }
    $id = [Guid]::NewGuid().ToString('N')
    $stage = Join-Path $base "TypeOn.stage-$id"
    $previous = Join-Path $base "TypeOn.previous-$id"
    try {
        $null = [IO.Directory]::CreateDirectory($stage)
        foreach ($entry in Get-ChildItem -LiteralPath $source -Force) {
            Copy-Item -LiteralPath $entry.FullName -Destination $stage -Recurse -Force
        }
        Assert-TypeOnRelease $stage $Version $PublisherCertificateSha256
        [IO.File]::WriteAllText((Join-Path $stage $marker), $Version.ToString())
        if ($installed) { [IO.Directory]::Move($install, $previous) }
        try {
            [IO.Directory]::Move($stage, $install)
        } catch {
            if ($installed) { [IO.Directory]::Move($previous, $install) }
            throw
        }
        if ($installed) {
            try {
                Remove-TypeOnDirectory $previous
            } catch {
                Write-Warning "TypeOn $Version was installed. Could not remove the previous installation at $previous. $($_.Exception.Message)"
            }
        }
    } finally {
        if (Test-Path -LiteralPath $stage) { Remove-TypeOnDirectory $stage }
    }
} finally {
    $lock.Dispose()
}
