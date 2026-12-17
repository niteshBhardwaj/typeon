param([Parameter(Mandatory)][string]$OutputDirectory)

# Compile the snapshot logic with an in-memory clipboard and real global memory.
$ErrorActionPreference = 'Stop'
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$exe = Join-Path $folder 'ClipboardFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /platform:x64 /define:TYPEON_CLIPBOARD_FIXTURE "/out:$exe" (Join-Path $PSScriptRoot 'ResponseClipboard.cs') (Join-Path $PSScriptRoot 'ClipboardFixture.cs')
if ($LASTEXITCODE) { throw 'Clipboard fixture failed to compile.' }
& $exe
if ($LASTEXITCODE) { throw 'Clipboard fixture failed.' }
