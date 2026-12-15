param([Parameter(Mandatory)][string]$OutputDirectory)

# Build a disposable label stress test. Do not install or ship its output.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$code = (Resolve-Path (Join-Path $PSScriptRoot '../WritingAssistant')).Path
$src = Join-Path $code 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$null = New-Item -ItemType Directory -Path "$folder/bin","$folder/obj/ref"

# WinUI resolves project references in the redirected output during XAML compilation.
foreach ($file in 'TypeOn.Preferences.dll','WritingAssistant.Badge.dll','WritingAssistant.Engine.dll','WritingAssistant.Focus.dll','writing_engine.dll') {
    Copy-Item -LiteralPath "$src/$file" -Destination "$folder/bin"
    Copy-Item -LiteralPath "$src/$file" -Destination "$folder/obj/ref"
}

foreach ($name in 'LauncherChrome.cs','ChatWindow.Layout.cs','ChatWindow.cs') {
    $source = [IO.File]::ReadAllText("$code/$name")
    $scaled = [regex]::Replace($source, 'FontSize = (12|13|14|15|17|20)\b', {
        param($match)
        'FontSize = ' + (2 * [int]$match.Groups[1].Value)
    })
    if ($scaled -eq $source) { throw "No scalable labels found in $name." }
    $scaled = $scaled.Replace('MaxWidth = 370, MinWidth = 0', 'MaxWidth = 370, MinWidth = 0, FontSize = 28')
    [IO.File]::WriteAllText("$folder/$name", $scaled)
}
@'
<Project>
<Target Name="LargeLabelFixture" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'WritingAssistant'">
  <ItemGroup>
    <Compile Remove="LauncherChrome.cs;ChatWindow.Layout.cs;ChatWindow.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)*.cs" />
  </ItemGroup>
  <Message Text="Testing enlarged launcher and chat controls" Importance="High" />
</Target>
</Project>
'@|Set-Content -LiteralPath "$folder/labels.targets" -Encoding utf8
dotnet build "$code/WritingAssistant.csproj" -c Release --no-restore -p:BuildProjectReferences=false `
    "-p:CustomAfterMicrosoftCommonTargets=$folder/labels.targets" "-p:IntermediateOutputPath=$folder/obj/" "-p:OutputPath=$folder/bin/"
if ($LASTEXITCODE) { throw 'Enlarged label build failed.' }
Write-Output "Label stress build available at $folder/bin/WritingAssistant.exe"
