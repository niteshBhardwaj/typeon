#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string] $PublishedPayload,
    [Parameter(Mandatory)][string] $OutputDirectory
)

# Only trusted local builds are suitable for this interactive QA kit.
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $PublishedPayload).Path.TrimEnd('\')
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $output) -or $output.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a new directory outside the publish tree.'
}
& (Join-Path $PSScriptRoot 'Test-TypeOnEngine.ps1') -Payload $source
$kit = [IO.Directory]::CreateDirectory((Join-Path $output 'Kit')).FullName
Copy-Item -LiteralPath $source -Destination (Join-Path $kit 'App') -Recurse -Force
foreach ($script in 'Test-TrayLifecycle.ps1','Test-DraftReview.ps1','DraftProbe.ps1','Use-DesktopRuntime.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../qa/$script") -Destination $kit
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-TypeOnSmokeKit.ps1') -Destination $kit

# Only the kit directory is shared. The guest has no writable host mapping.
$escaped = [Security.SecurityElement]::Escape($kit)
@"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$escaped</HostFolder>
      <SandboxFolder>C:\TypeOnQA</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -NoExit -File C:\TypeOnQA\Test-TypeOnSmokeKit.ps1</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath (Join-Path $output 'TypeOn.wsb') -Encoding utf8
Write-Output "Prepared offline desktop checks in $kit"
