param([Parameter(Mandatory)][int]$ComposerProcessId, [switch]$WaitForFocus, [string]$AppPath,
    [switch]$PreserveTextClipboard, [switch]$TestClipboardRestore, [switch]$WrappedDraft, [switch]$CheckMoveAside, [switch]$CheckBlankWriting,
    [switch]$DismissOnly, [switch]$PointerDot, [switch]$ResumeConnections, [ValidateRange(1,100)][int]$WritingCycles = 1, [string]$WritingTrace)

# Run interactively on a blank T3 Code composer with an empty clipboard by default.
# Never submit, launch an external service, read a different draft or close either application.
$ErrorActionPreference = 'Stop'
if ($PointerDot -and !$CheckBlankWriting) { throw 'Use -PointerDot with -CheckBlankWriting.' }
if ($CheckMoveAside -and $CheckBlankWriting) { throw 'Use -CheckMoveAside with the correction scenario.' }
if ($WritingCycles -gt 1 -and (!$CheckBlankWriting -or $DismissOnly -or !$WritingTrace)) {
    throw 'Repeated writing requires -CheckBlankWriting and a fresh -WritingTrace.'
}
if ($WritingTrace -and (Select-String -LiteralPath $WritingTrace -Pattern '\tDraft(Applied|Stale|Unconfirmed)\t' -Quiet)) {
    throw 'Use a trace without previous draft edits.'
}
if ($ResumeConnections -and !$DismissOnly) { throw 'Use -ResumeConnections with -CheckBlankWriting -DismissOnly.' }
if ($DismissOnly -and (!$CheckBlankWriting -or $PreserveTextClipboard -or $TestClipboardRestore)) {
    throw 'Use -DismissOnly with -CheckBlankWriting and no clipboard switches.'
}
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
. (Join-Path $PSScriptRoot 'WritingProbe.ps1')
. (Join-Path $PSScriptRoot 'ClipboardProbe.ps1')
# Use the same COM range array as the app. The legacy managed selection
# wrapper in Windows PowerShell can crash when Chromium changes its selection.
$runtime = '../WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64'
$expectedApp = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "$runtime/WritingAssistant.exe")).Path
}
$interop = (Resolve-Path -LiteralPath (Join-Path (Split-Path $expectedApp) 'Interop.UIAutomationClient.dll')).Path
Add-Type -Path $interop
Add-Type -ReferencedAssemblies $interop -TypeDefinition @'
using System;
using Interop.UIAutomationClient;
public static class ComposerSelection {
    static readonly IUIAutomation uia = new CUIAutomation();
    public static bool Matches(int owner, string selected) {
        var field = uia.GetFocusedElement();
        if (field == null || field.CurrentProcessId != owner || field.CurrentIsPassword != 0 ||
            field.CurrentClassName == null || !field.CurrentClassName.Contains("composer-tiptap")) return false;
        var pattern = field.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) as IUIAutomationTextPattern;
        if (pattern == null) return false;
        var ranges = pattern.GetSelection();
        return ranges != null && ranges.Length == 1 && ranges.GetElement(0).GetText(selected.Length+1) == selected;
    }
}
'@
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ComposerProbe {
    [StructLayout(LayoutKind.Explicit, Size=40)] struct Input {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        public Input(ushort key, bool up, ushort scan=0) : this() {
            Type = 1; Key = key; Scan = scan; Flags = (up ? 2u : 0) | (scan == 0 ? 0 : 4u);
        }
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
    static void Send(IntPtr window, params Input[] keys) {
        foreach (int key in new int[]{ 1, 2, 16, 17, 18, 91, 92 })
            if (GetAsyncKeyState(key) < 0) throw new InvalidOperationException("Release mouse and modifier keys.");
        if (GetForegroundWindow() != window ||
            SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) != keys.Length)
            throw new InvalidOperationException("T3 Code lost focus or input was not delivered.");
    }
    public static void TypeSample(IntPtr window, string sample) {
        var keys = new Input[2 * sample.Length];
        for (int i=0; i<sample.Length; i++) {
            if (sample[i] < ' ' || sample[i] > '~') throw new ArgumentException("Only single-line ASCII samples.");
            keys[i*2] = new Input(0, false, sample[i]);
            keys[i*2+1] = new Input(0, true, sample[i]);
        }
        Send(window, keys);
    }
    public static void Undo(IntPtr window) {
        Send(window, new Input(17,false), new Input(90,false), new Input(90,true), new Input(17,true));
    }
    public static void RemoveSample(IntPtr window) {
        Send(window, new Input(8,false), new Input(8,true));
    }
}
'@

function Test-ComposerText([string]$expected) {
    if ($field.Current.IsOffscreen -or $field.Current.IsPassword -or $value.Current.IsReadOnly) { return $false }
    return $pattern.DocumentRange.GetText($expected.Length + 1) -ceq $expected -and $value.Current.Value -ceq $expected
}
function Test-ComposerFocus {
    return [InlineProbe]::GetForegroundWindow() -eq $window -and $field.Current.HasKeyboardFocus -and
        [Windows.Automation.Automation]::Compare($field, [Windows.Automation.AutomationElement]::FocusedElement)
}
function Assert-Composer([string]$expected) {
    if (!(Test-ComposerText $expected) -or !(Test-ComposerFocus)) { throw 'Composer focus or text changed.' }
}
function Get-SampleRange([string]$phrase, [switch]$Last) {
    $range = $pattern.DocumentRange.FindText($phrase, $Last.IsPresent, $false)
    if (!$range -or $range.GetText(-1) -cne $phrase) { throw 'Missing sample range.' }
    return $range
}
function Test-Selection([string]$phrase) {
    return [ComposerSelection]::Matches($fixture.Id, $phrase)
}
function Wait-ComposerLauncher {
    Wait-InlineResult 'four suggestions for the sample' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -match '^TypeOn Floating Launcher.*\b4 suggestions\b' } |
            Select-Object -First 1
    }
}
function Confirm-ComposerClipboard([string]$phrase) {
    # The host can expose pasted text before TypeOn finishes its UIA readback.
    for ($attempt = 0; $attempt -lt 12; $attempt++) {
        if ($saved.WasRestored()) {
            Write-Output 'TypeOn restored the original clipboard formats.'
            return
        }
        Start-Sleep -Milliseconds 60
    }
    [void]$saved.VerifyAndRestore($phrase)
    Write-Output 'The QA harness restored the clipboard after verifying the test phrase.'
}
function Assert-ComposerEdit([string]$expected, [string]$clipboard) {
    try {
        Wait-InlineResult 'the exact edited draft and restored focus' {
            (Test-ComposerText $expected) -and (Test-ComposerFocus)
        } | Out-Null
    } catch {
        $unchanged = Test-ComposerText $sample
        $focused = Test-ComposerFocus
        throw "Composer edit not confirmed. Original intact=$unchanged, editor focused=$focused. No retry."
    }
    Confirm-ComposerClipboard $clipboard
    $script:clipboardPhrase = $null
    Assert-Composer $expected
    [ComposerProbe]::Undo($window)
    Wait-InlineResult 'one Undo restoring the exact sample' { Test-ComposerText $sample } | Out-Null
    Assert-Composer $sample
}

$fixture = Get-Process -Id $ComposerProcessId
if ($fixture.ProcessName -notin 'T3 Code (Beta)','T3 Code','t3code') { throw 'Not a T3 Code process.' }
$instances = @(Get-Process WritingAssistant)
if ($instances.Count -ne 1) { throw 'Run a single TypeOn instance.' }
$assistant = $instances[0]
if ($assistant.Path -ne $expectedApp) {
    throw 'Run the specified TypeOn package or the Release build from this checkout.'
}
$owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
if ($WaitForFocus) {
    Write-Output 'Focus the blank T3 Code composer within eight seconds, then leave the mouse and keyboard untouched.'
    Start-Sleep -Seconds 8
}
$window = [InlineProbe]::GetForegroundWindow()
$root = [Windows.Automation.AutomationElement]::FromHandle($window)
$field = [Windows.Automation.AutomationElement]::FocusedElement
$c = $field.Current
if ($root.Current.ProcessId -ne $fixture.Id -or $root.Current.ClassName -ne 'Chrome_WidgetWin_1' -or
    $c.ProcessId -ne $fixture.Id -or $c.IsPassword -or !$c.IsEnabled -or $c.FrameworkId -ne 'Chrome' -or
    $c.ControlType -ne [Windows.Automation.ControlType]::Edit -or $c.ClassName -notmatch '\bcomposer-tiptap\b') {
    throw 'Focus a blank T3 Code composer in the specified process.'
}
$value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
$pattern = $field.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
$blank = [string][char]10
Assert-Composer $blank
$prefix = 'Good news. '
if ($WrappedDraft) {
    $prefix = 'Please try the new app before the team meeting on Friday. We can review the notes together and share the final draft with the rest of the team. '
}
$passage = 'I am try to fix teh app in order to go. Please utilize the template.'
$sample = $prefix + $passage
$improved = 'I am trying to fix the app to go. Please use the template.'
$changes = [ordered]@{ 'try' = 'trying'; 'teh' = 'the'; 'in order to' = 'to'; 'utilize the template' = 'use the template' }
$actions = [ordered]@{
    Improve = $improved
    Proofread = 'I am trying to fix the app in order to go. Please utilize the template.'
    Shorten = 'I am try to fix teh app to go. Please utilize the template.'
}
$known = @($sample)
foreach ($expected in $actions.Values) { $known += $prefix + $expected }
foreach ($key in $changes.Keys) { $known += $prefix + $passage.Replace($key, $changes[$key]) }
$cursor = New-Object InlineProbe+Point
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
$clipboardPhrase = $null
$clipboardOwner = New-Object System.Windows.Forms.Control
$seeded = $false
$seedError = $null
$seed = 'TypeOn QA ' + [guid]::NewGuid().ToString('N') + " Caf$([char]0xe9)`r`nSecond line"
try {
    Assert-Composer $blank
    if ($TestClipboardRestore) {
        $empty = [ResponseClipboard]::new($clipboardOwner.Handle, $false)
        $empty.SeedEmpty($seed)
        $seeded = $true
    }
    if (!$DismissOnly) {
        $saved = [ResponseClipboard]::new($clipboardOwner.Handle, ($PreserveTextClipboard -or $TestClipboardRestore))
    }
    Assert-Composer $blank
    if ($CheckBlankWriting) {
        for ($cycle = 1; $cycle -le $WritingCycles; $cycle++) {
            $dot = Wait-InlineResult 'T3 writing dot' { Find-OwnedElement $assistant 'Write with TypeOn' }
            Assert-Composer $blank
            if ($PointerDot) {
                $box = $dot.Current.BoundingRectangle
                $point = New-Object InlineProbe+Point
                $point.X = $box.X + $box.Width / 2
                $point.Y = $box.Y + $box.Height / 2
                $hit = [InlineProbe]::WindowFromPoint($point)
                $marker = [InlineProbe]::GetAncestor($hit, 2)
                [InlineProbe]::Hover($fixture.Id, $assistant.Id, $hit, $point.X, $point.Y)
                Start-Sleep -Milliseconds 350
                Assert-Composer $blank
                $hit = [InlineProbe]::WindowFromPoint($point)
                if ([InlineProbe]::GetAncestor($hit, 2) -ne $marker) { throw 'Marker vanished on hover.' }
                [InlineProbe]::Move($fixture.Id, $assistant.Id, $hit, $point.X, $point.Y, $true)
            } else {
                $dot.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            }
            $starter = Wait-InlineResult 'design prompt starter' { Find-OwnedElement $assistant 'Describe your design idea' }
            $starter.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $manual = Wait-InlineResult 'manual draft' { Find-OwnedElement $assistant 'Write myself' }
            $manual.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $preview = Wait-InlineResult 'draft preview' { Find-OwnedElement $assistant 'Editable draft' -Edit }
            $synthetic = "Design a quiet reading app with bookmarks. Sample $cycle."
            $known = @($synthetic)
            $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($synthetic)
            $paste = Wait-InlineResult 'T3 paste' { Find-OwnedElement $assistant 'Paste into T3 Code' }
            if (!(Test-ComposerText $blank)) { throw 'The blank composer changed.' }
            if ($DismissOnly) {
                if (!$paste.Current.IsEnabled) { throw 'Paste was unavailable.' }
                if ($ResumeConnections) {
                    Invoke-WritingControl WritingEdit
                    $brief = 'Create a quiet reading app.'
                    Set-Value (Get-WritingControl WritingPrompt) $brief
                    Invoke-WritingControl WritingConnect
                    Wait-InlineResult 'keep draft confirmation' {
                        (Get-WritingControl WritingConnect).Current.Name -eq 'Keep draft and continue'
                    } | Out-Null
                    Invoke-WritingControl WritingConnect
                    Invoke-WritingControl ResumeWriting
                    Wait-InlineResult 'restored T3 brief' { (Get-Value (Get-WritingControl WritingPrompt)) -ceq $brief } | Out-Null
                    Invoke-WritingControl WritingManual
                    Get-WritingControl WritingCopy | Out-Null
                    if ((Get-Value (Get-WritingControl WritingPreview)) -cne $synthetic -or
                        (Find-WritingControl WritingInsert) -or !(Test-ComposerText $blank)) {
                        throw 'Resuming lost work, retained insertion permission or edited the composer.'
                    }
                    Write-Output 'PASS T3 Connections restored the brief and preview, with Copy only and the composer unchanged'
                    return
                }
                $close = Wait-InlineResult 'close writing prompt' { Find-OwnedElement $assistant 'Close writing prompt' }
                $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Wait-InlineResult 'unchanged blank composer with focus' { (Test-ComposerFocus) -and (Test-ComposerText $blank) } | Out-Null
                Assert-Composer $blank
                if ($PointerDot) {
                    Wait-InlineResult 'marker returning to the still-empty composer' {
                        Find-OwnedElement $assistant 'Write with TypeOn'
                    } | Out-Null
                    Write-Output 'PASS T3 mouse hover, click and marker return after dismissal'
                }
                Write-Output 'PASS T3 dot, design starter, editable preview, paste availability, dismissal and focus return without clipboard access'
                return
            }
            $saved.CheckUnchanged()
            $clipboardPhrase = $synthetic
            $paste.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Wait-InlineResult 'the unsent T3 draft and restored focus' { (Test-ComposerFocus) -and (Test-ComposerText $synthetic) } | Out-Null
            if ($WritingTrace) {
                Wait-InlineResult "TypeOn confirmed edit $cycle" {
                    $events = @(Select-String -LiteralPath $WritingTrace -Pattern '\tDraft(Applied|Stale|Unconfirmed)\t')
                    if ($events.Count -gt $cycle -or $events.Line -match '\tDraft(Stale|Unconfirmed)\t') {
                        throw 'Unexpected T3 edit result. No retry.'
                    }
                    $events.Count -eq $cycle
                } | Out-Null
            }
            Confirm-ComposerClipboard $synthetic
            $clipboardPhrase = $null
            Assert-Composer $synthetic
            [ComposerProbe]::Undo($window)
            Wait-InlineResult 'one Undo restoring the empty T3 composer' { Test-ComposerText $blank } | Out-Null
            Assert-Composer $blank
            $saved.CheckUnchanged()
            if ($cycle % 10 -eq 0) { Write-Output "Verified $cycle T3 edits and single Undos." }
        }
        Write-Output 'PASS T3 writing dot, design starter, unsent draft, one Undo and clipboard recovery'
        return
    }
    [ComposerProbe]::TypeSample($window, $sample)
    Wait-InlineResult 'the exact synthetic draft' { Test-ComposerText $sample } | Out-Null
    if ($WrappedDraft) {
        Wait-InlineResult 'second occurrence on a later line' {
            $first = (Get-SampleRange 'try').GetBoundingRectangles()
            $last = (Get-SampleRange 'try' -Last).GetBoundingRectangles()
            $first.Count -and $last.Count -and $last[0].Y -gt $first[0].Y
        } | Out-Null
        Write-Output 'Verified the two occurrences of try are on different lines.'
    }
    foreach ($original in $changes.Keys) {
        Wait-ComposerLauncher | Out-Null
        Assert-Composer $sample
        $boxes = (Get-SampleRange $original -Last).GetBoundingRectangles()
        # A phrase may wrap. Hover over the widest visible line of that phrase.
        $b = $boxes | Where-Object { $_.Width -gt 0 -and $_.Height -gt 0 } | Sort-Object Width -Descending | Select-Object -First 1
        if (!$b) { throw 'Missing word rectangle.' }
        $point = New-Object InlineProbe+Point
        $point.X = $b.X + $b.Width/2
        $point.Y = $b.Y + $b.Height/2
        [InlineProbe]::Move($fixture.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($point), $point.X, $point.Y, $false)
        $replacement = $changes[$original]
        $choice = Wait-InlineResult "popup for $original" { Find-OwnedElement $assistant "Copy and replace with $replacement" }
        if ($CheckMoveAside -and $original -eq 'teh') {
            $move = Wait-InlineResult 'move popup beside spelling mark' { Find-OwnedElement $assistant 'Move aside' }
            $top = $move.Current.BoundingRectangle.Top
            Invoke-TestButton $move
            Wait-InlineResult 'spelling popup moved' {
                $back = Find-OwnedElement $assistant 'Move back'
                $back -and [Math]::Abs($back.Current.BoundingRectangle.Top - $top) -gt 2
            } | Out-Null
            Assert-Composer $sample
            $choice = Wait-InlineResult 'same suggestion after moving' {
                Find-OwnedElement $assistant "Copy and replace with $replacement"
            }
            Write-Output 'Passed moving the T3 spelling popup while retaining the original composer.'
        }
        $button = if ($original -eq 'teh') { $choice } else {
            Wait-InlineResult "enabled Copy and replace for $original" {
                if (Find-OwnedElement $assistant "Copy and replace with $replacement") {
                    Find-OwnedElement $assistant 'Copy and replace'
                }
            }
        }
        Assert-Composer $sample
        $saved.CheckUnchanged()
        $clipboardPhrase = $replacement
        Invoke-TestButton $button
        Assert-ComposerEdit ($prefix + $passage.Replace($original, $replacement)) $clipboardPhrase
        $clipboardPhrase = $null
        Write-Output "Passed T3 Code hover, exact replacement and one Undo for '$original'."
    }

    # Chromium can publish the restored text before it finishes undoing the
    # last inline edit. Allow reanalysis to settle before each selection so
    # the toolbar cannot depend on a pending text change for its next update.
    # First abandon an Improve preview by changing the selection in the
    # editor. The old replacement must disappear without writing anything.
    foreach ($scenario in (@('MoveSelection') + @($actions.Keys))) {
        $action = if ($scenario -eq 'MoveSelection') { 'Improve' } else { $scenario }
        Wait-ComposerLauncher | Out-Null
        Start-Sleep -Milliseconds 650
        $expected = $actions[$action]
        Assert-Composer $sample
        (Get-SampleRange $passage).Select()
        Wait-InlineResult 'only the last two sentences selected' { Test-Selection $passage } | Out-Null
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        Invoke-LocalSelectionAction $action
        Wait-InlineResult "local $action preview" {
            $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
            if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $expected }
        } | Out-Null
        Assert-Composer $sample
        if (!(Test-Selection $passage)) { throw 'The selection changed.' }
        $accept = Wait-InlineResult 'accept selection' { Find-OwnedElement $assistant 'Copy and replace' }
        if ($scenario -eq 'MoveSelection') {
            (Get-SampleRange 'Please utilize the template.').Select()
            Wait-InlineResult 'changed selection retiring the previous preview' {
                (Test-Selection 'Please utilize the template.') -and
                    !(Find-OwnedElement $assistant 'Suggested text' -Edit) -and
                    !(Find-OwnedElement $assistant 'Copy and replace')
            } | Out-Null
            Assert-Composer $sample
            $saved.CheckUnchanged()
            Write-Output 'Passed T3 Code selection change with stale preview dismissed and clipboard intact.'
            continue
        }
        $saved.CheckUnchanged()
        $clipboardPhrase = $expected
        Invoke-TestButton $accept
        Assert-ComposerEdit ($prefix + $expected) $clipboardPhrase
        $clipboardPhrase = $null
        Write-Output "Passed T3 Code selection $action, preserved prefix and one Undo."
    }

    Wait-ComposerLauncher | Out-Null
    Assert-Composer $sample
    $caret = Get-SampleRange $passage
    $caret.MoveEndpointByRange([Windows.Automation.Text.TextPatternRangeEndpoint]::End, $caret,
        [Windows.Automation.Text.TextPatternRangeEndpoint]::Start)
    $caret.Select()
    Wait-InlineResult 'a caret without a selection' { Test-Selection '' } | Out-Null
    Invoke-TestLauncher (Wait-ComposerLauncher)
    Invoke-PanelButton 'Improve writing'
    Invoke-PanelButton 'Preview local fixes'
    $full = $prefix + $improved
    Wait-InlineResult 'local paragraph preview' {
        $preview = Find-OwnedElement $assistant 'Suggested rewrite' -Edit
        if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $full }
    } | Out-Null
    if (!(Test-ComposerText $sample)) { throw 'Draft changed before paragraph replacement.' }
    $saved.CheckUnchanged()
    $clipboardPhrase = $full
    Invoke-PanelButton 'Copy and replace'
    Assert-ComposerEdit $full $clipboardPhrase
    $clipboardPhrase = $null
    Write-Output 'Passed T3 Code full paragraph Improve and one Undo.'
    Wait-ComposerLauncher | Out-Null
    Write-Output 'Passed T3 Code launcher recovery after paragraph acceptance and Undo.'
} finally {
    if ($restore -and [InlineProbe]::GetForegroundWindow() -eq $window) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    if ($dpi -ne [IntPtr]::Zero) { [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi) }
    try {
        if ($clipboardPhrase -and !$saved.WasRestored()) { [void]$saved.VerifyAndRestore($clipboardPhrase) }
    } catch { Write-Warning "Could not verify clipboard recovery. $($_.Exception.Message)" }
    finally {
        try {
            if ($seeded) {
                [void]$empty.VerifyAndRestore($seed)
                Write-Output 'Verified the original synthetic Unicode clipboard text and restored the empty clipboard.'
            }
        } catch {
            $seedError = $_
            Write-Warning 'Could not confirm the synthetic clipboard. No further clipboard writes will be attempted.'
        } finally { $clipboardOwner.Dispose() }
    }
    if (!$DismissOnly -and (Test-ComposerFocus)) {
        foreach ($phrase in $known) {
            if (!(Test-ComposerText $phrase)) { continue }
            (Get-SampleRange $phrase).Select()
            Wait-InlineResult 'exact test text selected for cleanup' { Test-Selection $phrase } | Out-Null
            Assert-Composer $phrase
            if (!(Test-Selection $phrase)) { throw 'Test selection changed before cleanup.' }
            [ComposerProbe]::RemoveSample($window)
            Wait-InlineResult 'blank composer' { Test-ComposerText $blank } | Out-Null
            Write-Output 'Verified the composer is empty. Nothing was sent.'
            break
        }
    }
}
Assert-Composer $blank
if ($seedError) { throw $seedError }
if ($seeded) { $empty.CheckUnchanged() } else { $saved.CheckUnchanged() }
