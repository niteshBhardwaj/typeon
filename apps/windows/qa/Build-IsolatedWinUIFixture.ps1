param([Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidateSet('Labels','TrayOutage','ReducedMotion','HighContrast','Chat','Guided','Correction')][string]$Scenario)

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

if ($Scenario -eq 'Correction') {
    $replace = 'MainWindow.Inference.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $start = $source.IndexOf('var preview = chatGptId is not null')
    $end = $source.IndexOf('if (!Current())', $start)
    if ($start -lt 0 -or $end -le $start) { throw 'Missing preview fixture boundaries.' }
    $local = @'
            await Task.Delay(100, run.Token);
            var preview = new SamplePreview(new InferenceAttempt(
                new(1, Guid.NewGuid(), Guid.NewGuid(), request.Revision, ["We were ready.", "We are ready."]),
                null, PassageRedacted: request.Text.StartsWith("Masked")), null);
'@
    $source = $source.Substring(0, $start) + $local + [Environment]::NewLine + $source.Substring($end)
    $source = $source.Replace('profiles?.Active is null || !hasDraft', '!hasDraft').Replace(
        'sampleReady && profiles?.Active is not null;', 'sampleReady; PreviewInference.Content = "Local correction fixture"; OnlineOptions.IsExpanded = true;').Replace(
        '!PreviewInference.IsEnabled || account is null', '!PreviewInference.IsEnabled')
    [IO.File]::WriteAllText("$folder/$replace", $source)
} elseif ($Scenario -eq 'Guided') {
    $replace = 'MainWindow.GuidedWriting.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $start = $source.IndexOf('string? planId = ChatGptForChat;')
    $end = $source.IndexOf('guidedWriting = window;')
    if ($start -lt 0 -or $end -le $start) { throw 'Missing guided writing fixture boundaries.' }
    $local = @'
        bool current = true;
        guidedWriting?.Close();
        var window = new GuidedWritingWindow(recipe, null, () => current, async (text, instruction, token) =>
        {
            // Deliberately complete stale requests, even if the caller cancelled.
            await Task.Delay(text == "Slow" ? 2000 : 120);
            if (text == "Timeout") return new(null, "timeout");
            if (text == "Revoke") current = false;
            string reply = text == "Empty" ? " " : text + " / " + instruction.Split('\n').Last();
            return new(new(1, Guid.NewGuid(), Guid.NewGuid(), 0, [reply]), null);
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(window.Content, "LocalGuidedFixture");
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Substring(0, $start) + $local + [Environment]::NewLine + $source.Substring($end))
} elseif ($Scenario -eq 'Chat') {
    $replace = 'ChatWindow.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $marker = 'this.passageShortcut = passageShortcut;'
    if ($source.Split([string[]]@($marker), [StringSplitOptions]::None).Length -ne 2) { throw 'Expected one Chat constructor.' }
    $local = @'
        int attempts = 0;
        this.account = null;
        this.plan = new Plan("offline-fixture", async (request, token) =>
        {
            int attempt = ++attempts;
            await Task.Delay(attempt == 1 ? 30000 : 100, token);
            if (attempt == 2) return new InferenceAttempt(null, "timeout");
            return new InferenceAttempt(new(request.SchemaVersion, request.ContextId, request.RequestId,
                request.Revision, ["Offline reply"]), null);
        });
        AutomationProperties.SetItemStatus(prompt, "Local fixture");
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Replace($marker, $marker + [Environment]::NewLine + $local))
} elseif ($Scenario -eq 'HighContrast') {
    # Exercise TypeOn's contrast branches without changing the desktop theme.
    # Keep the disconnected prompt read-only and leave sending disabled.
    $replace = 'WorkspaceLayout.cs;ChatWindow.cs;ChatWindow.Layout.cs'
    $observe = @"
        void ReportFocus()
        {
            bool visible = focusRing.Visibility == Visibility.Visible;
            bool valid = focusRing.ActualWidth > 0 && focusRing.ActualHeight > 0 &&
                focusRing.BorderThickness.Top >= 2 && !focusRing.IsHitTestVisible &&
                focusRing.BorderBrush is SolidColorBrush brush &&
                brush.Color.Equals(InlineCardPalette.ToXamlColor(System.Drawing.SystemColors.WindowText));
            AutomationProperties.SetItemStatus(prompt, !visible ? "Hidden" : valid ? "Outlined" : "Invalid");
        }
        focusRing.SizeChanged += (_, _) => ReportFocus();
        focusRing.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ReportFocus());
"@
    $patches = @{
        'WorkspaceLayout.cs' = @('HighContrast => System.Windows.Forms.SystemInformation.HighContrast;', 'HighContrast => true;')
        'ChatWindow.cs' = @('commandsButton.IsEnabled = prompt.IsEnabled;', 'commandsButton.IsEnabled = false; prompt.IsReadOnly = true; prompt.IsEnabled = true; send.IsEnabled = false;')
        'ChatWindow.Layout.cs' = @('var shadow = new Border', $observe + [Environment]::NewLine + '        var shadow = new Border')
    }
    foreach ($name in $patches.Keys) {
        $source = [IO.File]::ReadAllText("$code/$name")
        $from, $to = $patches[$name]
        if ($source.Split([string[]]@($from), [StringSplitOptions]::None).Length -ne 2) { throw "Expected one contrast fixture target in $name." }
        [IO.File]::WriteAllText("$folder/$name", $source.Replace($from, $to))
    }
} elseif ($Scenario -eq 'ReducedMotion') {
    $replace = 'WorkspaceLayout.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $patched = $source.Replace('MotionEnabled => Settings.AnimationsEnabled && !HighContrast;', 'MotionEnabled => false;')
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
