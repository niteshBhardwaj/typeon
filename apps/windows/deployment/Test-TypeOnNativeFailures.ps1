#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string] $PublishedPayload,
    [Parameter(Mandatory)][string] $OutputDirectory
)

# Use an independent copy. No binaries in the damaged tree are ever executed.
$ErrorActionPreference = 'Stop'
$probe = Join-Path $PSScriptRoot 'Test-TypeOnEngine.ps1'
$source = (Resolve-Path -LiteralPath $PublishedPayload).Path.TrimEnd('\')
$root = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $root) -or $root.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a fresh test directory outside the published payload.'
}
& $probe -Payload $source
Copy-Item -LiteralPath $source -Destination $root -Recurse -Force

function Assert-Rejected([string] $Name, [string] $Expected) {
    try {
        & $probe -Payload $root | Out-Null
    } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        Write-Output "Passed rejection of $Name."
        return
    }
    throw "Unexpected acceptance of $Name."
}

function Test-Substitution([string] $Name, [string] $Replacement, [string] $Expected) {
    $path = Join-Path $root $Name
    $original = [IO.File]::ReadAllBytes($path)
    try {
        [IO.File]::WriteAllBytes($path, [IO.File]::ReadAllBytes((Join-Path $root $Replacement)))
        Assert-Rejected "$Name replaced by $Replacement" $Expected
    } finally {
        [IO.File]::WriteAllBytes($path, $original)
    }
}

Test-Substitution 'WritingAssistant.exe' 'WritingAssistant.dll' 'Expected a native Windows component'
Test-Substitution 'nvdaControllerClient.dll' 'Microsoft.Windows.Workloads.Resources_ec.dll' 'Expected x64 native code'
Test-Substitution 'writing_engine.dll' 'WritingAssistant.dll' 'Expected a native x64 checker'
Test-Substitution 'hostpolicy.dll' 'WritingAssistant.exe' 'PE type does not match file extension'
foreach ($name in 'wuceffectsi.dll','Microsoft.UI.Xaml.Internal.dll') {
    $path = Join-Path $root $name
    Rename-Item -LiteralPath $path -NewName "$name.omitted"
    try {
        Assert-Rejected "missing $name" ("(Missing |Unresolved native dependency: )" + [regex]::Escape($name))
    } finally {
        Rename-Item -LiteralPath "$path.omitted" -NewName $name
    }
}
& $probe -Payload $root
