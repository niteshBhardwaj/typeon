#Requires -Version 7.0
[CmdletBinding(DefaultParameterSetName='Engine')]
param(
    [Parameter(Mandatory, ParameterSetName='Engine', Position=0)][string] $Engine,
    [Parameter(Mandatory, ParameterSetName='Payload')][string] $Payload
)

# Read import descriptors without loading or executing the published binaries.
$ErrorActionPreference = 'Stop'
function Get-Imports($Reader, [bool]$Delayed) {
    $header = $Reader.PEHeaders.PEHeader
    $directory = if ($Delayed) { $header.DelayImportTableDirectory } else { $header.ImportTableDirectory }
    if (!$directory.RelativeVirtualAddress -and !$directory.Size) { return }
    # Delay descriptors use an RVA at offset 4, ordinary ones at offset 12.
    $stride = if ($Delayed) { 32 } else { 20 }
    $nameOffset = if ($Delayed) { 4 } else { 12 }
    if (!$directory.RelativeVirtualAddress -or $directory.Size -lt $stride) { throw 'Invalid import directory.' }
    $table = [byte[]]$Reader.GetSectionData($directory.RelativeVirtualAddress).GetContent(0, $directory.Size)
    for ($offset = 0; $offset + $stride -le $table.Length; $offset += $stride) {
        $nameRva = [BitConverter]::ToInt32($table, $offset + $nameOffset)
        if (!$nameRva) { return }
        if ($Delayed -and !([BitConverter]::ToUInt32($table, $offset) -band 1)) {
            throw 'Expected RVA-based delay imports.'
        }
        $section = $Reader.GetSectionData($nameRva)
        $name = [byte[]]$section.GetContent(0, [Math]::Min(256, $section.Length))
        $end = [Array]::IndexOf($name, [byte]0)
        if ($end -le 0) { throw 'Malformed dependency name.' }
        [Text.Encoding]::ASCII.GetString($name, 0, $end)
    }
    throw 'Missing import table terminator.'
}

if ($Payload) {
    . (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')
    $root = (Resolve-Path -LiteralPath $Payload).Path
    Assert-NoLinks $root
    Assert-TypeOnPayload $root
    $files = Get-ChildItem -LiteralPath $root -File -Force | Where-Object Extension -in '.dll','.exe'
    $Engine = (Get-Item -LiteralPath (Join-Path $root 'writing_engine.dll')).FullName
} else {
    $files = Get-Item -LiteralPath $Engine
    $Engine = $files.FullName
}

$native = $delayedCount = $directCount = 0
foreach ($file in $files) {
    $checker = $file.FullName -eq $Engine
    $stream = $file.OpenRead()
    $reader = $null
    try {
        $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
        $headers = $reader.PEHeaders
        if ($checker -and ($headers.CoffHeader.Machine -ne 'Amd64' -or !$headers.IsDll -or $headers.CorHeader)) {
            throw 'Expected a native x64 checker DLL.'
        }
        if (!$headers.PEHeader) { throw 'Missing PE header.' }
        if ($headers.CorHeader) {
            if ($file.Extension -eq '.exe' -or $file.Name -in 'coreclr.dll','hostfxr.dll','hostpolicy.dll',
                'Microsoft.UI.Xaml.dll','Microsoft.WindowsAppRuntime.dll','nvdaControllerClient.dll') {
                throw 'Expected a native Windows component.'
            }
            continue
        }
        if ($headers.IsDll -ne ($file.Extension -eq '.dll')) { throw 'PE type does not match file extension.' }
        $direct = @(Get-Imports $reader $false)
        $delayed = @(Get-Imports $reader $true)
        if ($checker -and !$direct.Count) { throw 'Missing checker imports.' }
        # The Windows App SDK ships this ARM64 companion alongside its x64 DLL.
        $companion = $file.Name -eq 'Microsoft.Windows.Workloads.Resources_ec.dll' -and
            $headers.CoffHeader.Machine -eq 'Arm64' -and
            (Test-Path -LiteralPath (Join-Path $root 'Microsoft.Windows.Workloads.Resources.dll') -PathType Leaf)
        if ($headers.CoffHeader.Machine -ne 'Amd64' -and !$companion) {
            throw 'Expected x64 native code.'
        }
        $native++
        $directCount += $direct.Count
        $delayedCount += $delayed.Count
        foreach ($name in ($direct + $delayed)) {
            if ($name -match '^(vcruntime|msvcp|concrt|vcomp)\d.*\.dll$') {
                throw "External Visual C++ runtime dependency: $name"
            }
            if (!$Payload -or $name -match '^(api|ext)-ms-') { continue }
            if ($name -match '[\\/:]' -or $name -in '.', '..') { throw 'Expected a dependency filename.' }
            if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf) -and
                !(Test-Path -LiteralPath (Join-Path ([Environment]::SystemDirectory) $name) -PathType Leaf)) {
                throw "Unresolved native dependency: $name"
            }
        }
        if ($checker) { Write-Output "Verified x64 checker imports: $($direct -join ', ')" }
    } catch {
        throw "$($file.Name) failed import inspection. $($_.Exception.Message)"
    } finally {
        if ($reader) { $reader.Dispose() }
        $stream.Dispose()
    }
}
if ($Payload) { Write-Output "Verified $native native images, $directCount direct and $delayedCount delayed imports." }
