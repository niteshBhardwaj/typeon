param([Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidateSet('Labels','TrayOutage','ReducedMotion')][string]$Scenario)

# Build a disposable WinUI test fixture. Do not install or ship its output.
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

if ($Scenario -eq 'ReducedMotion') {
    $replace = 'WorkspaceLayout.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $patched = $source.Replace('MotionEnabled => Settings.AnimationsEnabled && !System.Windows.Forms.SystemInformation.HighContrast;', 'MotionEnabled => false;')
    if ($patched -eq $source) { throw 'The shared animation setting was not found.' }
    [IO.File]::WriteAllText("$folder/$replace", $patched)
} elseif ($Scenario -eq 'TrayOutage') {
    # Only the disposable build fails the first seven registrations. Leave the
    # real retry timer and the eighth call to Shell_NotifyIcon untouched.
    $source = [IO.File]::ReadAllText("$code/TrayIcon.cs")
    $needle = '        NotifyIconData data = IconData();'
    $start = $source.IndexOf('private bool Register()')
    if ($start -lt 0) { throw 'Missing tray registration method.' }
    $index = $source.IndexOf($needle, $start)
    if ($index -lt 0 -or $index -gt $start + 100) { throw 'Unexpected tray registration code.' }
    $fault = @"
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--qa-draft-only") >= 0)
        {
            string log = System.IO.Path.Combine(AppContext.BaseDirectory, "tray-attempts.txt");
            System.IO.File.AppendAllText(log, Environment.TickCount64 + Environment.NewLine);
            if (++qaAttempts <= 7) return false;
        }
"@
    $patched = $source.Insert($index, $fault + [Environment]::NewLine).Insert($start, "private int qaAttempts;`r`n    ")
    [IO.File]::WriteAllText("$folder/TrayIcon.cs", $patched)
    $replace = 'TrayIcon.cs'
} else {
    $replace = 'LauncherChrome.cs;ChatWindow.Layout.cs;ChatWindow.cs'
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
}
@'
<Project>
<Target Name="DesktopFixture" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'WritingAssistant'">
  <ItemGroup>
    <Compile Remove="REPLACE_SOURCES" />
    <Compile Include="$(MSBuildThisFileDirectory)*.cs" />
  </ItemGroup>
  <Message Text="Building isolated WinUI fixture" Importance="High" />
</Target>
</Project>
'@.Replace('REPLACE_SOURCES', $replace) | Set-Content -LiteralPath "$folder/fixture.targets" -Encoding utf8
dotnet build "$code/WritingAssistant.csproj" -c Release --no-restore -p:BuildProjectReferences=false `
    "-p:CustomAfterMicrosoftCommonTargets=$folder/fixture.targets" "-p:IntermediateOutputPath=$folder/obj/" "-p:OutputPath=$folder/bin/"
if ($LASTEXITCODE) { throw 'Desktop fixture build failed.' }
Write-Output "Desktop fixture build available at $folder/bin/WritingAssistant.exe"
