#Requires -Version 7.0
param([Parameter(Mandatory)][string] $Engine)

# Inspect the published PE without loading it. A developer machine can already
# have the VC++ runtime and conceal a broken self-contained release.
$ErrorActionPreference = 'Stop'
$stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Engine).Path)
try {
    $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
    $headers = $reader.PEHeaders
    if ($headers.CoffHeader.Machine -ne 'Amd64' -or !$headers.IsDll -or $headers.CorHeader) {
        throw 'Expected a native x64 checker DLL.'
    }
    $directory = $headers.PEHeader.ImportTableDirectory
    if (!$directory.RelativeVirtualAddress -or $directory.Size -lt 20) { throw 'Missing checker imports.' }
    $table = [byte[]]$reader.GetSectionData($directory.RelativeVirtualAddress).GetContent(0, $directory.Size)
    $imports = for ($offset = 0; $offset + 20 -le $table.Length; $offset += 20) {
        # IMAGE_IMPORT_DESCRIPTOR has a 32-bit name RVA at byte 12.
        $nameRva = [BitConverter]::ToInt32($table, $offset + 12)
        if (!$nameRva) { break }
        $section = $reader.GetSectionData($nameRva)
        $name = [byte[]]$section.GetContent(0, [Math]::Min(256, $section.Length))
        $end = [Array]::IndexOf($name, [byte]0)
        if ($end -le 0) { throw 'Malformed checker dependency name.' }
        [Text.Encoding]::ASCII.GetString($name, 0, $end)
    }
    if (!$imports) { throw 'Empty checker import table.' }
    $external = @($imports) -match '^(vcruntime|msvcp|concrt|vcomp)\d.*\.dll$'
    if ($external) { throw "Checker requires an external Visual C++ runtime: $external" }
    Write-Output "Verified x64 checker imports: $($imports -join ', ')"
} finally {
    if ($reader) { $reader.Dispose() }
    $stream.Dispose()
}
