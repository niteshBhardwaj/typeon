#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string] $PublishedPayload,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $PublishedTestEditor
)

# Only trusted local builds are suitable for this interactive QA kit.
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $PublishedPayload).Path.TrimEnd('\')
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $output) -or $output.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a new directory outside the publish tree.'
}
& (Join-Path $PSScriptRoot 'Test-TypeOnEngine.ps1') -Payload $source
if ($PublishedTestEditor) {
    . (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')
    $editor = (Resolve-Path -LiteralPath $PublishedTestEditor).Path.TrimEnd('\')
    Assert-NoLinks $editor
    if ($output.StartsWith($editor + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $editor.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $source.StartsWith($editor + '\', [StringComparison]::OrdinalIgnoreCase) -or $source -eq $editor) {
        throw 'Keep the app, test editor and kit in separate directories.'
    }
    foreach ($name in 'WritingAssistant.TestEditor.exe','WritingAssistant.TestEditor.dll','coreclr.dll','hostpolicy.dll','System.Windows.Forms.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $editor $name) -PathType Leaf)) {
            throw "Use a self-contained test editor publish. Missing $name."
        }
    }
}
$kit = [IO.Directory]::CreateDirectory((Join-Path $output 'Kit')).FullName
Copy-Item -LiteralPath $source -Destination (Join-Path $kit 'App') -Recurse -Force
foreach ($script in 'Test-TrayLifecycle.ps1','Test-StartupProfile.ps1','Test-DraftReview.ps1','Test-CompatibleApi.ps1','DraftProbe.ps1','Use-DesktopRuntime.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../qa/$script") -Destination $kit
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-TypeOnSmokeKit.ps1') -Destination $kit
if ($PublishedTestEditor) {
    Copy-Item -LiteralPath $editor -Destination (Join-Path $kit 'Editor') -Recurse -Force
    foreach ($script in 'Test-ReviewKeyboard.ps1','Test-ReviewConfirmation.ps1','Test-InlineReview.ps1','ReviewProbe.ps1','Measure-Idle.ps1',
        'Test-WriteWithTypeOn.ps1','WritingProbe.ps1') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../qa/$script") -Destination $kit
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "QA-README.txt") -Destination $kit
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-TypeOnHardware.ps1') -Destination $kit
}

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
