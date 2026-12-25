param([Parameter(Mandatory)][ValidateSet('chrome','msedge')][string]$Browser,
    [Parameter(Mandatory)][ValidatePattern('^TypeOn-range-[a-f0-9-]{36}$')][string]$Title,
    [switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Use-DesktopRuntime.ps1"
. "$PSScriptRoot/ReviewProbe.ps1"
if (!$BuildOnly -and (Get-Process WritingAssistant -ErrorAction SilentlyContinue)) { throw 'Quit TypeOn before the isolated check.' }
$folder = (New-Item -ItemType Directory "$PSScriptRoot/../../../evidence/build/$Title").FullName
$code = (Resolve-Path "$PSScriptRoot/../WritingAssistant").Path
$source = [IO.File]::ReadAllText("$code.Focus/ComposerEdit.cs")
$start = $source.IndexOf('FailureHint = "Check the selection and release any shortcut keys.";')
$end = $source.IndexOf('private static bool ModifiersReleased(')
if ($start -lt 0 -or $end -le $start) { throw 'Composer boundary changed.' }
# No clipboard or dispatch code in this copy. Only report a verified range.
$stub = @'
if (replacement != "beautifully" || selected is not { } span || !HasSelection(span.Start, span.End)) return;
        void Mark(string name) => System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, name), "verified");
        if (Environment.GetEnvironmentVariable("TYPEON_RANGE_SIMULATE") != "1")
        {
            Mark("confirmed.txt");
            return;
        }
        ConfirmedText = DispatchOnce(4, () => { Mark("confirmed.txt"); return 4u; },
            sent => Dispatched = sent, seq => { if (seq == 1) Mark("observed.txt"); }, 1,
            snapshot.ComposerText, span, replacement, Read, Thread.Sleep);
    }

'@
$ask = $env:TYPEON_RANGE_POPUP -eq 'ask'
$translate = $env:TYPEON_RANGE_POPUP -eq 'translate'
$rephrase = $env:TYPEON_RANGE_POPUP -eq 'rephrase'
$popup = $env:TYPEON_RANGE_POPUP -in 'fixes','improve','ask','translate','rephrase'
if ($popup) {
    if ($env:TYPEON_RANGE_SIMULATE -ne '1') { throw 'Use simulated confirmation for popup tests.' }
    $expected = if ($env:TYPEON_RANGE_POPUP -eq 'improve') { 'We were ready. Use the box to go. ' } else { 'We were ready. Use the box now.' }
    if ($rephrase) { $expected = 'To keep the team informed, we need to set a launch date by Friday.' }
    $stub = $stub.Replace('"beautifully"', ('"' + $expected + '"'))
}
$prefix = $source.Substring(0,$start)
if ($env:TYPEON_RANGE_DROP_AFTER_CONFIRM -eq '1') {
    $read = 'public string? Read() => Current()?.Read();'
    if (!$prefix.Contains($read)) { throw 'Composer read boundary changed.' }
    $prefix = $prefix.Replace($read, @'
public string? Read()
    {
        if (!System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "observed.txt")))
            return Current()?.Read();
        System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "extra-read.txt"), "unexpected");
        return null;
    }
'@)
}
if (!$prefix.Contains('selectionSequence = GetClipboardSequenceNumber();')) { throw 'Missing clipboard preflight.' }
$prefix = $prefix.Replace('GetClipboardSequenceNumber()', 'FixtureSequence()')
$sequenceStub = @'
    private int sequenceReads;
    private uint FixtureSequence() => Environment.GetEnvironmentVariable("TYPEON_RANGE_BLOCK") switch
    {
        "zero" => 0u,
        "changed" => ++sequenceReads == 1 ? 1u : 2u,
        _ => 1u
    };

'@
$fixtureSource = $prefix + $stub + $sequenceStub + $source.Substring($end)
if ($env:TYPEON_RANGE_SLOW_ACK -eq '1') {
    # Model a cached caret before exposing the real browser selection.
    # Only the disposable assembly has this delay. Never fabricate success.
    $needle = 'if (!ConfirmRange(originalSelection, (start, end), Active, Selection,'
    if (!$fixtureSource.Contains($needle)) { throw 'Selection fixture boundary changed.' }
    $delayed = @'
        var delay = new System.Diagnostics.Stopwatch();
        (int Start, int End)? ReadDelayed()
        {
            if (!delay.IsRunning) delay.Start();
            if (delay.ElapsedMilliseconds < 750) return (0, 0);
            return Selection();
        }
        if (!ConfirmRange(originalSelection, (start, end), Active, ReadDelayed,
'@
    $fixtureSource = $fixtureSource.Replace($needle, $delayed)
}
[IO.File]::WriteAllText("$folder/ComposerEdit.cs", $fixtureSource)
@'
<Project>
  <Target Name="RangeFixture" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'WritingAssistant.Focus'">
    <ItemGroup>
      <Compile Remove="ComposerEdit.cs" />
      <Compile Include="$(MSBuildThisFileDirectory)ComposerEdit.cs" />
    </ItemGroup>
  </Target>
</Project>
'@ | Set-Content "$folder/range.targets" -Encoding utf8
dotnet build "$code.Focus/WritingAssistant.Focus.csproj" -c Release --no-restore `
    "-p:CustomAfterMicrosoftCommonTargets=$folder/range.targets" "-p:IntermediateOutputPath=$folder/obj/" "-p:OutputPath=$folder/probe/" > "$folder/build.log"
if ($LASTEXITCODE) { throw "Fixture build failed. See $folder/build.log" }
if ($BuildOnly) {
    Write-Output "Built range probe in $folder/probe without launching TypeOn."
    return
}
$sourceApp = "$code/bin/Release/net10.0-windows10.0.19041.0/win-x64"
if ($env:TYPEON_RANGE_PAYLOAD) {
    $sourceApp = (Resolve-Path -LiteralPath $env:TYPEON_RANGE_PAYLOAD).Path
    foreach ($file in 'WritingAssistant.exe','WritingAssistant.Focus.dll','writing_engine.dll','coreclr.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $sourceApp $file) -PathType Leaf)) {
            throw "Expected a self-contained range test payload. Missing $file."
        }
    }
    if ($folder.StartsWith($sourceApp.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep the range probe outside its source payload.'
    }
}
Copy-Item -LiteralPath $sourceApp -Destination "$folder/bin" -Recurse
$dll = 'WritingAssistant.Focus.dll'
Copy-Item -LiteralPath "$folder/probe/$dll" -Destination "$folder/bin/$dll" -Force
$bytes = [IO.File]::ReadAllBytes("$folder/bin/$dll")
if (![Text.Encoding]::Unicode.GetString($bytes).Contains('confirmed.txt') -and
    ![Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1).Contains('confirmed.txt')) {
    throw 'Range-only assembly missing.'
}
if ($ask -or $translate -or $rephrase) {
    if (!$env:TYPEON_RANGE_ASK_FIXTURE -or $env:TYPEON_RANGE_COPY_FIXTURE -or (!$rephrase -and $env:TYPEON_RANGE_BLOCK)) {
        throw 'Ask, Rephrase and Translate require the isolated CustomSelection fixture.'
    }
    $app = "$folder/bin/WritingAssistant.dll"
    Copy-Item -LiteralPath "$env:TYPEON_RANGE_ASK_FIXTURE/WritingAssistant.dll" -Destination $app -Force
    $bytes = [IO.File]::ReadAllBytes($app)
    $marker = if ($rephrase) { 'FixtureSelectionCopy' } elseif ($translate) { 'Local translation fixture' } else { 'Local answer fixture' }
    if (![Text.Encoding]::Unicode.GetString($bytes).Contains($marker) -and
        ![Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1).Contains($marker)) {
        throw "Rebuild the isolated CustomSelection provider. Missing $marker."
    }
}
$testCopy = ![string]::IsNullOrWhiteSpace($env:TYPEON_RANGE_COPY_FIXTURE)
if ($testCopy) {
    $app = "$folder/bin/WritingAssistant.dll"
    Copy-Item -LiteralPath "$env:TYPEON_RANGE_COPY_FIXTURE/WritingAssistant.dll" -Destination $app -Force
    $bytes = [IO.File]::ReadAllBytes($app)
    if (![Text.Encoding]::Unicode.GetString($bytes).Contains('fixture-copy-only.txt') -and
        ![Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1).Contains('fixture-copy-only.txt')) {
        throw 'Refusing to test Copy without the isolated clipboard stub.'
    }
}
Add-Type 'using System.Runtime.InteropServices; public class RangeProbe {
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
}'
$seq = [RangeProbe]::GetClipboardSequenceNumber()
$fixture = @(Get-Process $Browser | Where-Object { $_.MainWindowTitle.StartsWith($Title) })
if ($fixture.Count -ne 1) { throw 'Missing disposable browser.' }
$fixture = $fixture[0]
$trace = "$folder/focus.tsv"
$profile = (New-Item -ItemType Directory "$folder/profile").FullName
'{"finished":true}' | Set-Content "$profile/first-use.json" -Encoding ascii
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
    [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
    $assistant = Start-Process "$folder/bin/WritingAssistant.exe" -WindowStyle Hidden -PassThru -ArgumentList @(
        ('"--preferences-dir=' + $profile + '"'), ('"--focus-trace=' + $trace + '"'))
    # A fresh self-contained copy also starts its own runtime. Keep all
    # post-launch interaction deadlines unchanged.
    $startupSeconds = if ($env:TYPEON_RANGE_PAYLOAD) { 25 } else { 8 }
    if ($popup) {
        Invoke-TestButton (Wait-InlineResult 'writing tools' { Find-OwnedElement $assistant 'Open writing tools for selection' } $startupSeconds)
        if ($translate) {
            Invoke-SelectionOption 'Translate'
            $picker = Wait-InlineResult 'target language' { Find-SelectionControl 'SelectionLanguage' }
            Test-TranslationWheel $picker
            $close = Wait-InlineResult 'close after scrolling' { Find-OwnedElement $assistant 'Close writing tools' }
            $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Wait-InlineResult 'browser focus restored' { [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle } | Out-Null
            Write-Output "PASS $Browser target list scrolled, no unsolicited action and one simulated translation"
            return
        }
        if ($ask) {
            Invoke-SelectionOption 'Ask'
            $question = Wait-InlineResult 'focused question' {
                $box = Find-OwnedElement $assistant 'Ask about this selection' -Edit
                if ($box -and $box.Current.HasKeyboardFocus) { $box }
            }
            $question.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('How many units?')
            $send = Wait-InlineResult 'Send' { Find-OwnedElement $assistant 'Send' }
            if ($env:TYPEON_RANGE_ASK_CHANGED -eq '1') {
                Set-Content -LiteralPath "$folder/bin/ask-ready.txt" -Value 'ready'
                Wait-InlineResult 'synthetic source edit' { Test-Path "$folder/bin/ask-changed.txt" } | Out-Null
                $send.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Wait-InlineResult 'stale selection rejected' {
                    Select-String -Path $trace -SimpleMatch 'SelectionAskSelectionChanged' -Quiet
                } | Out-Null
                if ((Select-String -Path $trace -SimpleMatch 'SelectionAskRequested' -Quiet) -or
                    (Find-OwnedElement $assistant 'Copy')) { throw 'Stale Ask was sent or published.' }
                return
            }
            $send.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Wait-InlineResult 'synthetic answer' { Find-OwnedElement $assistant 'Model used Local answer fixture' -TextBlock } | Out-Null
            $answer = Find-OwnedElement $assistant 'Suggested text' -Edit
            if ($answer.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne '12 units.' -or
                !$question.Current.HasKeyboardFocus -or !(Find-OwnedElement $assistant 'Copy') -or
                (Find-OwnedElement $assistant 'Copy and replace') -or (Find-OwnedElement $assistant 'Accept')) {
                throw 'Expected a focused question and copy-only answer.'
            }
            $close = Find-OwnedElement $assistant 'Close writing tools'
            $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Wait-InlineResult 'browser focus restored' { [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle } | Out-Null
            Write-Output "PASS $Browser Ask used only the selected passage and returned a copy-only answer"
            return
        }
        if ($rephrase) {
            Invoke-SelectionOption 'Rephrase'
            $option = Wait-InlineResult 'second rephrase' { Find-SelectionControl 'SelectionVersion2' }
            if ($option.Current.Name -cne $expected) { throw 'Unexpected second rephrase.' }
            Invoke-TestButton $option
            $selection = [Windows.Automation.SelectionItemPattern]::Pattern
            Wait-InlineResult 'choice updated' { $option.GetCurrentPattern($selection).Current.IsSelected } | Out-Null
            $button = Wait-InlineResult 'Replace selected version' { Find-OwnedElement $assistant 'Replace' }
            if ($env:TYPEON_RANGE_BLOCK -eq 'edited') {
                $invoke = $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
                Set-Content -LiteralPath "$folder/bin/rephrase-ready.txt" -Value 'ready'
                Wait-InlineResult 'changed browser passage' { Test-Path "$folder/bin/rephrase-edited.txt" } | Out-Null
                # The selection watcher may already have dismissed this preview.
                try { $invoke.Invoke() } catch [Windows.Automation.ElementNotAvailableException] {}
                Wait-InlineResult 'rejected stale rephrase' {
                    Select-String -Path $trace -Pattern 'SelectionRephraseStale|SelectionCardHidden' -Quiet
                } | Out-Null
                if ((Test-Path "$folder/bin/confirmed.txt") -or
                    (Select-String -Path $trace -Pattern 'SelectionRephrase(Applied|Unconfirmed)' -Quiet)) {
                    throw 'Stale selection triggered dispatch.'
                }
                Write-Output "PASS $Browser refused stale Rephrase"
                return
            }
        } else {
            $button = Wait-InlineResult 'priority fixes' { Find-OwnedElement $assistant 'Apply fixes' }
        }
        if ($env:TYPEON_RANGE_POPUP -eq 'improve') {
            Invoke-TestButton (Wait-InlineResult 'Improve' { Find-OwnedElement $assistant 'Improve' })
            $button = Wait-InlineResult 'explicit preview' { Find-OwnedElement $assistant 'Replace' }
        }
        Invoke-TestButton $button
        if ($env:TYPEON_RANGE_BLOCK -in 'zero','changed','unconfirmed') {
            $sent = $env:TYPEON_RANGE_BLOCK -eq 'unconfirmed'
            $outcome = if ($sent) { 'Unconfirmed' } else { 'Unavailable' }
            Wait-InlineResult 'refused or unconfirmed selection' {
                Select-String -Path $trace -Pattern "Selection(LocalFixes|Improve|Rephrase)$outcome" -Quiet
            } | Out-Null
            if ($rephrase) {
                $choice = Wait-InlineResult 'retained second choice' { Find-SelectionControl 'SelectionVersion2' }
                if (!$choice.GetCurrentPattern($selection).Current.IsSelected -or $choice.Current.Name -cne $expected) {
                    throw 'Recovery lost the selected rephrasing.'
                }
            } else {
                $preview = Wait-InlineResult 'retained suggestion' { Find-OwnedElement $assistant 'Suggested text' -Edit }
                if ($preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $expected.TrimEnd()) {
                    throw 'Recovery changed the suggestion.'
                }
            }
            Wait-InlineResult 'manual copy available' { Find-OwnedElement $assistant 'Copy' } | Out-Null
            if ($sent) {
                Wait-InlineResult 'clipboard warning after uncertain edit' {
                    Find-OwnedElement $assistant 'Copy replaces clipboard contents. Check the field before pasting.' -TextBlock
                } | Out-Null
            }
            $retry = (Find-OwnedElement $assistant 'Replace') -or (Find-OwnedElement $assistant 'Apply fixes')
            if ($retry -eq $sent -or (Test-Path "$folder/bin/confirmed.txt") -ne $sent -or
                (Test-Path "$folder/bin/observed.txt") -or @(Select-String -Path $trace -SimpleMatch 'SelectionAcceptRequested').Count -ne 1) {
                throw 'Unexpected dispatch, retry state or confirmation.'
            }
            Write-Output "PASS $Browser $outcome preserved the suggestion and gated retry"
            return
        }
        $eventName = if ($rephrase) { 'SelectionRephraseApplied' } elseif ($env:TYPEON_RANGE_POPUP -eq 'improve') { 'SelectionImproveApplied' } else { 'SelectionLocalFixesApplied' }
        Wait-InlineResult 'single confirmed replacement' {
            (Test-Path "$folder/bin/observed.txt") -and
                @(Select-String -Path $trace -SimpleMatch 'SelectionAcceptRequested').Count -eq 1 -and
                @(Select-String -Path $trace -SimpleMatch $eventName).Count -eq 1
        } | Out-Null
        if (Test-Path "$folder/bin/extra-read.txt") { throw 'Editor was queried again after exact confirmation.' }
        Write-Output "PASS $Browser $env:TYPEON_RANGE_POPUP replacement accepted and confirmed"
        return
    }
    $line = Wait-InlineResult 'browser spelling underline' {
        if (Test-Path $trace) { Get-Content $trace | Where-Object { $_ -match 'UnderlinePainted' } | Select-Object -Last 1 }
    } $startupSeconds
    $boxes = ($line -split "\t")[6] -split ';'
    if ($boxes.Count -ne 2) { throw 'Expected two distinct spelling underlines.' }
    $box = $boxes[1]
    $x,$y,$w,$h = [int[]]($box -split ',')
    $point = New-Object InlineProbe+Point
    $point.X = $x+$w/2
    $point.Y = $y+$h/2
    [InlineProbe]::Hover($fixture.Id,$fixture.Id,[InlineProbe]::WindowFromPoint($point),$point.X,$point.Y)
    $choice = Wait-InlineResult 'beautifully alternative' { Find-OwnedElement $assistant 'Copy and replace with beautifully' }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Invoke-TestButton $choice
    if ($env:TYPEON_RANGE_BLOCK -in 'zero','changed') {
        $reason = if ($env:TYPEON_RANGE_BLOCK -eq 'zero') {
            'Windows could not verify the clipboard.'
        } else { 'The clipboard changed during selection.' }
        Wait-InlineResult 'visible paste refusal' {
            Find-OwnedElement $assistant "No paste was sent. $reason Copy instead replaces clipboard contents." -TextBlock
        } | Out-Null
        $copy = Wait-InlineResult 'manual copy' { Find-OwnedElement $assistant 'Copy instead' }
        if ($testCopy) {
            $marker = "$folder/bin/fixture-copy-only.txt"
            if (Test-Path $marker) { throw 'Copy ran without permission.' }
            Invoke-TestButton $copy
            Wait-InlineResult 'retry feedback' {
                Find-OwnedElement $assistant 'Could not copy. Try again when the clipboard is available.' -TextBlock
            } | Out-Null
            if ([IO.File]::ReadAllText($marker) -ne '1') { throw 'Unexpected initial copy count.' }
            Invoke-TestButton (Wait-InlineResult 'copy retry' { Find-OwnedElement $assistant 'Copy instead' })
            Wait-InlineResult 'copy confirmation' { Select-String -LiteralPath $trace -SimpleMatch 'ReviewCopied' -Quiet } | Out-Null
            if ([IO.File]::ReadAllText($marker) -ne '11') { throw 'Unexpected retry count.' }
            Write-Output "PASS $Browser exact alternative copied on explicit retry using the stub"
        }
        if ((Test-Path "$folder/bin/confirmed.txt") -or (Select-String -LiteralPath $trace -SimpleMatch 'ReviewApplied' -Quiet)) {
            throw 'Blocked paste reached dispatch.'
        }
        Write-Output "PASS $Browser blocked $env:TYPEON_RANGE_BLOCK sequence and showed the reason"
        return
    }
    Wait-InlineResult 'verified browser range' { Test-Path "$folder/bin/confirmed.txt" } | Out-Null
    if ($env:TYPEON_RANGE_SLOW_ACK -eq '1' -and $watch.ElapsedMilliseconds -lt 750) {
        throw 'Selection confirmed before the simulated acknowledgement.'
    }
    Write-Output "PASS $Browser selection confirmed in $($watch.ElapsedMilliseconds) ms including click guard"
    if ($env:TYPEON_RANGE_SIMULATE -eq '1') {
        Wait-InlineResult 'desktop acknowledgement and remaining underline' {
            if (!(Test-Path "$folder/bin/observed.txt")) { return $false }
            $events = Get-Content $trace
            if (@($events -match 'ReviewApplied').Count -ne 1 -or @($events -match 'ReviewAcceptDispatched').Count -ne 1) { return $false }
            $last = $events | Where-Object { $_ -match 'UnderlinePainted' } | Select-Object -Last 1
            ($last -split "`t")[6] -eq $boxes[0]
        } | Out-Null
        Write-Output 'PASS TypeOn confirmed the new text and painted only the first underline'
    }
} finally {
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
    if ($assistant -and !$assistant.HasExited) { $assistant.Kill(); $assistant.WaitForExit(5000) | Out-Null }
    $finalSequence = [RangeProbe]::GetClipboardSequenceNumber()
    # Only the newly created disposable binaries are expendable. Retain logs.
    if (!$assistant -or $assistant.HasExited) {
        $bin = (Resolve-Path -LiteralPath "$folder/bin").Path
        if ($bin -eq [IO.Path]::Combine($folder, 'bin')) { Remove-Item -LiteralPath $bin -Recurse -Force }
    }
    if ($seq -ne $finalSequence) { throw 'Clipboard sequence changed.' }
    if (!$seq) { Write-Warning 'Clipboard sequence unavailable at both checks. Clipboard verification inconclusive.' }
    else { Write-Output 'PASS clipboard sequence unchanged during desktop probe' }
}
