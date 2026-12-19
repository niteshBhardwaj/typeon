param(
    [Parameter(Mandatory)][ValidateSet('Notepad', 'WordPad')][string]$Editor,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$AppPath,
    [switch]$CheckDocumentActions,
    [switch]$CheckBlankWriting,
    [ValidateRange(1,100)][int]$WritingCycles = 1,
    [switch]$CheckCopy
)

# Windows PowerShell 5.1 with a local TypeOn instance. Only the uniquely
# named sample is eligible for edits or cleanup, even in tabbed Notepad.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
$wordpad = Join-Path $env:ProgramFiles 'Windows NT/Accessories/wordpad.exe'
$rich = $Editor -eq 'WordPad'
if ($CheckBlankWriting -and ($rich -or !$AppPath)) { throw 'Blank writing requires an isolated Notepad check with -AppPath.' }
if ($WritingCycles -gt 1 -and !$CheckBlankWriting) { throw 'Repeated writing requires -CheckBlankWriting.' }
if ($rich -and !(Test-Path -LiteralPath $wordpad)) { throw 'WordPad is not installed.' }
$instances = @(Get-Process WritingAssistant -ErrorAction SilentlyContinue)
$assistant = $null
if ($AppPath) {
    if ($instances.Count) { throw 'Close TypeOn before running the isolated package test.' }
    $AppPath = (Resolve-Path -LiteralPath $AppPath).Path
    if ([IO.Path]::GetFileName($AppPath) -ne 'WritingAssistant.exe') { throw 'Expected WritingAssistant.exe.' }
} else {
    if ($instances.Count -ne 1) { throw 'Run one TypeOn Release instance before the test.' }
    $assistant = $instances[0]
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$name = 'TypeOn-' + [guid]::NewGuid().ToString('N')
$lead = 'Test heading.'
$line = 'We was ready. Use teh box in order to go.'
$fixed = 'We were ready. Use the box to go.'
$tail = if ($rich) { 'This feature do not work.' } else { 'Final paragraph.' }
$original = $lead + [char]13 + $line + [char]13 + $tail
if ($rich) {
    $path = Join-Path $folder ($name + '.rtf')
    $rtf = '{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}{\colortbl;\red0\green35\blue136;}\f0\fs28 ' +
        $lead + '\par \b\i\cf1 ' + $line + '\b0\i0\cf0\par This feature d{\ul o} not work.}'
    [IO.File]::WriteAllText($path, $rtf, [Text.Encoding]::ASCII)
} else {
    $path = Join-Path $folder ($name + '.txt')
    if ($CheckBlankWriting) { $original = '' }
    [IO.File]::WriteAllText($path, ($original -replace "\r",[Environment]::NewLine), [Text.Encoding]::ASCII)
}

function Wait-EditorCount([int]$count) {
    $label = if ($count) { "^TypeOn Floating Launcher, $count suggestions?$" } else { '^TypeOn Floating Launcher$' }
    Wait-InlineResult "$count suggestions in $Editor" {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -match $label } |
            Select-Object -First 1
    }
}

function Assert-WordPadStyle([string]$phrase, [int]$weight, [bool]$italic, [int]$color) {
    $range = $pattern.DocumentRange.FindText($phrase, $false, $false)
    if (!$range -or $range.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -ne $weight -or
        $range.GetAttributeValue([Windows.Automation.TextPattern]::IsItalicAttribute) -ne $italic -or
        $range.GetAttributeValue([Windows.Automation.TextPattern]::ForegroundColorAttribute) -ne $color -or
        $range.GetAttributeValue([Windows.Automation.TextPattern]::FontSizeAttribute) -ne 14 -or
        $range.GetAttributeValue([Windows.Automation.TextPattern]::FontNameAttribute) -ne 'Segoe UI') {
        throw 'Unexpected font, emphasis, size or color in WordPad.'
    }
}

function Test-SampleActive {
    $fixture.Refresh()
    if ($rich) { return $fixture.MainWindowTitle -like "$name*WordPad" }
    return $fixture.MainWindowTitle -like "*$name*" -and $tab.Current.Name -like "*$name*" -and
        $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
}

function Assert-EditorDraft([string]$expected) {
    if (!(Test-SampleActive)) { throw 'The test document is no longer active.' }
    Wait-InlineResult "exact $Editor text" {
        $pattern.DocumentRange.GetText($original.Length + 32) -ceq $original.Replace($line, $expected)
    } | Out-Null
    if (!$rich) { return }
    Assert-WordPadStyle $lead 400 $false 0
    Assert-WordPadStyle $expected 700 $true 8921856
    Assert-WordPadStyle 'This feature' 400 $false 0
}

function Assert-EditorEdit([string]$expected, [int]$remaining, [string]$before = $line, [int]$count = 3) {
    Assert-EditorDraft $expected
    # Wait for the editor read-back. Undo during confirmation looks like a
    # competing edit and would leave the unconfirmed-change popup open.
    Wait-EditorCount $remaining | Out-Null
    Wait-InlineResult 'editor focus' { $field.Current.HasKeyboardFocus } | Out-Null
    Move-ToWord $lead
    Assert-EditorDraft $expected
    [InlineProbe]::Undo($fixture.Id, $handle)
    Assert-EditorDraft $before
    [InlineProbe]::Select($fixture.Id, $handle, $start+2, $start+2)
    Wait-EditorCount $count | Out-Null
}

function Move-ToWord([string]$word) {
    $range = $pattern.DocumentRange.FindText($word, $false, $false)
    $box = $range.GetBoundingRectangles() | Sort-Object Width -Descending | Select-Object -First 1
    if (!$box) { throw "Missing $Editor text rectangle." }
    [InlineProbe]::Move($fixture.Id, $fixture.Id, $handle, $box.X+$box.Width/2, $box.Y+$box.Height/2, $false)
}

function Close-WordPadSample {
    if (!$fixture -or $fixture.HasExited) { return }
    # WordPad can ask to save after Undo. Only dismiss the prompt for the exact
    # temporary path, after confirming the restored document and window identity.
    $fixture.Refresh()
    if (!$root -or !$pattern -or $fixture.MainWindowTitle -notlike "$name*WordPad" -or
        $pattern.DocumentRange.GetText($original.Length+1) -cne $original) {
        Write-Warning 'WordPad did not match the restored test document. Left it open.'
        return
    }
    $main = $fixture.MainWindowHandle
    [void]$fixture.CloseMainWindow()
    $dialog = $null
    for ($i = 0; $i -lt 40; $i++) {
        if ($fixture.WaitForExit(100)) { return }
        $foreground = [InlineProbe]::GetForegroundWindow()
        if ($foreground -eq [IntPtr]::Zero -or $foreground -eq $main) { continue }
        $candidate = [Windows.Automation.AutomationElement]::FromHandle($foreground)
        if ($candidate.Current.ProcessId -eq $fixture.Id -and $candidate.Current.ClassName -eq '#32770') {
            $dialog = $candidate
            break
        }
    }
    $any = [Windows.Automation.Condition]::TrueCondition
    if (!$dialog) {
        $fixture.Refresh()
        if ($fixture.HasExited -or $fixture.MainWindowHandle -eq [IntPtr]::Zero) { return }
        throw 'Could not identify the WordPad test prompt.'
    }
    $controls = $dialog.FindAll([Windows.Automation.TreeScope]::Descendants, $any)
    $cancelSave = $controls | Where-Object { $_.Current.AutomationId -eq 'CommandButton_7' -and
        $_.Current.ProcessId -eq $fixture.Id -and $_.Current.Name -eq "Don't Save" } | Select-Object -First 1
    $prompt = 'Do you want to save changes to {0}?' -f $path
    if (!$cancelSave -or $controls[0].Current.Name -cne $prompt -or
        [InlineProbe]::GetForegroundWindow() -ne [IntPtr]$dialog.Current.NativeWindowHandle) {
        throw 'Unexpected WordPad prompt. Left it open.'
    }
    $rect = $cancelSave.Current.BoundingRectangle
    $point = New-Object InlineProbe+Point
    $point.X = $rect.X + $rect.Width/2
    $point.Y = $rect.Y + $rect.Height/2
    [InlineProbe]::Move($fixture.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($point), $point.X, $point.Y, $true)
    if (!$fixture.WaitForExit(3500)) { throw 'The test instance of WordPad did not exit.' }
}

function Close-NotepadSample {
    if (!$fixture -or $fixture.HasExited) { return }
    if (!$tab -or !$pattern -or !(Test-SampleActive) -or
        $pattern.DocumentRange.GetText($original.Length+1) -cne $original) {
        Write-Warning 'Notepad did not match the restored test document. Left it open.'
        return
    }
    $close = $tab.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CloseButton'))
    if (!$close -or $close.Current.ProcessId -ne $fixture.Id) { throw 'Could not identify the test tab close button.' }
    $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 100
        $fixture.Refresh()
        if ($fixture.HasExited -or $fixture.MainWindowTitle -notlike "*$name*") { return }
    }
    throw 'Notepad did not close the test tab.'
}

$fixture = $root = $pattern = $tab = $null
$cursor = New-Object InlineProbe+Point
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
try {
    if ($rich) {
        $fixture = Start-Process -FilePath $wordpad -ArgumentList ('"' + $path + '"') -PassThru
        # WordPad can start behind the previous editor. Identify the owned sample
        # before asking its verified text field for focus, just as for Notepad.
        $root = Wait-InlineResult 'the new WordPad window' {
            if ((Test-SampleActive) -and $fixture.MainWindowHandle -ne [IntPtr]::Zero) {
                [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
            }
        }
        $documents = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, 'RichEdit50W', [Windows.Automation.PropertyConditionFlags]::IgnoreCase)
        $field = Wait-InlineResult 'the new WordPad document' {
            $root.FindAll([Windows.Automation.TreeScope]::Descendants, $documents) |
                Where-Object { !$_.Current.IsOffscreen -and !$_.Current.IsPassword -and $_.Current.ProcessId -eq $fixture.Id } |
                Select-Object -First 1
        }
    } else {
        Start-Process -FilePath notepad.exe -ArgumentList ('"' + $path + '"')
        # The launch process can hand off to an existing Notepad window.
        $fixture = Wait-InlineResult 'the new Notepad document' {
            Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object {
                $_.MainWindowTitle -like "*$name*" -and ($CheckBlankWriting -or $_.MainWindowHandle -eq [InlineProbe]::GetForegroundWindow())
            } | Select-Object -First 1
        }
        $root = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
        $tabs = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TabItem)
        $tab = Wait-InlineResult 'the sample tab' {
            $root.FindAll([Windows.Automation.TreeScope]::Descendants, $tabs) |
                Where-Object { $_.Current.Name -like "*$name*" -and $_.Current.ProcessId -eq $fixture.Id } | Select-Object -First 1
        }
        if (!(Test-SampleActive)) { throw 'The new tab is not selected.' }
        if ($CheckBlankWriting) { [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle) }
        $documents = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, 'RichEditD2DPT')
        $field = Wait-InlineResult 'the Notepad text field' {
            $root.FindAll([Windows.Automation.TreeScope]::Descendants, $documents) |
                Where-Object { !$_.Current.IsOffscreen -and !$_.Current.IsPassword -and $_.Current.ProcessId -eq $fixture.Id } |
                Select-Object -First 1
        }
    }
    $pattern = $field.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
    $handle = [IntPtr]$field.Current.NativeWindowHandle
    $start = $lead.Length + 1
    Assert-EditorDraft $line
    if (!$field.Current.HasKeyboardFocus -or ($rich -and [InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle)) {
        $field.SetFocus()
    }
    if ($rich) { [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle) }
    Wait-InlineResult 'test field focus' {
        $fixture.MainWindowHandle -eq [InlineProbe]::GetForegroundWindow() -and $field.Current.HasKeyboardFocus
    } | Out-Null
    if ($rich) {
        # Wait until the rich editor has published focus before moving off
        # the heading. WordPad can reset the caret during initial layout.
        Wait-InlineResult 'WordPad accessibility focus' {
            $focused = [Windows.Automation.AutomationElement]::FocusedElement
            $focused -and $focused.Current.ProcessId -eq $fixture.Id -and
                $focused.Current.NativeWindowHandle -eq $field.Current.NativeWindowHandle
        } | Out-Null
    }
    if ($AppPath) {
        # Keep the checker off until the exact scratch document owns focus.
        $excluded = @((Get-Process).ProcessName | Where-Object { $_ -ne $Editor } | Sort-Object -Unique)
        $excluded | ConvertTo-Json | Set-Content -LiteralPath "$folder/exclusions.json" -Encoding UTF8
        $options = @(('"--preferences-dir=' + $folder + '\profile"'), ('"--exclusions-file=' + $folder + '\exclusions.json"'),
            ('"--focus-trace=' + $folder + '\focus.tsv"'))
        Assert-EditorDraft $line
        if ($rich -and $fixture.MainWindowHandle -ne [InlineProbe]::GetForegroundWindow()) {
            $root.SetFocus()
            [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
        }
        Wait-InlineResult 'sample focus before package startup' {
            $fixture.MainWindowHandle -eq [InlineProbe]::GetForegroundWindow() -and $field.Current.HasKeyboardFocus
        } | Out-Null
        $assistant = Start-Process -FilePath $AppPath -ArgumentList $options -WindowStyle Hidden -PassThru
        $startup = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath "$folder/focus.tsv") -or
               !(Select-String -LiteralPath "$folder/focus.tsv" -SimpleMatch 'FloatingLauncherShown' -Quiet)) {
            if ($assistant.HasExited -or $startup.Elapsed.TotalSeconds -gt 30) { throw 'Package launcher failed to start.' }
            Start-Sleep -Milliseconds 100
        }
        Assert-EditorDraft $line
    }
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    if ($CheckBlankWriting) {
        for ($cycle = 1; $cycle -le $WritingCycles; $cycle++) {
            $dot = Wait-InlineResult "Notepad writing dot $cycle" { Find-OwnedElement $assistant 'Write with TypeOn' }
            Assert-EditorDraft $line
            if (!$field.Current.HasKeyboardFocus) { throw 'The sample field lost focus.' }
            $dot.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $manual = Wait-InlineResult 'manual draft' { Find-OwnedElement $assistant 'Write myself' }
            $manual.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $draft = Wait-InlineResult 'editable draft' { Find-OwnedElement $assistant 'Editable draft' -Edit }
            $inputPattern = $draft.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            if ($inputPattern.Current.Value -ne '') { throw 'Previous preview was retained.' }
            $value = "First paragraph.`rSecond paragraph, sample $cycle."
            $inputPattern.SetValue($value)
            $insert = Wait-InlineResult 'Notepad insert' { Find-OwnedElement $assistant 'Insert into Notepad' }
            Assert-EditorDraft $line
            $insert.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Wait-InlineResult 'verified Notepad draft' {
                (Test-SampleActive) -and $field.Current.HasKeyboardFocus -and $pattern.DocumentRange.GetText(100) -ceq $value
            } | Out-Null
            # The editor can paint before the asynchronous readback finishes.
            # Undoing during that interval intentionally invalidates the edit.
            Wait-InlineResult "confirmed Notepad edit $cycle" {
                $events = @(Select-String -LiteralPath "$folder/focus.tsv" -Pattern '\tDraft(Applied|Unconfirmed|Stale)\t')
                if ($events.Count -gt $cycle -or $events.Line -match '\tDraft(Unconfirmed|Stale)\t') {
                    throw 'Unexpected or unconfirmed draft dispatch.'
                }
                $events.Count -eq $cycle
            } | Out-Null
            if (!(Test-SampleActive) -or !$field.Current.HasKeyboardFocus -or $pattern.DocumentRange.GetText(100) -cne $value) {
                throw 'Notepad changed before Undo.'
            }
            [InlineProbe]::Undo($fixture.Id, $handle)
            Assert-EditorDraft $line
            if ($cycle % 10 -eq 0) { Write-Output "Verified $cycle insertions and single Undos." }
        }
        Write-Output "PASS $WritingCycles Notepad blank document cycles, two paragraphs, exact readback and one Undo"
        return
    }
    [InlineProbe]::Select($fixture.Id, $handle, $start+2, $start+2)
    Wait-EditorCount 3 | Out-Null
    $cases = [ordered]@{ was = 'were'; teh = 'the'; 'in order to' = 'to' }
    foreach ($word in $cases.Keys) {
        $replacement = $cases[$word]
        Move-ToWord $word
        $choice = Wait-InlineResult "popup for $word" { Find-OwnedElement $assistant "Replace with $replacement" }
        $button = if ($word -eq 'teh') { $choice } else {
            Wait-InlineResult "enabled Accept for $word" {
                if (Find-OwnedElement $assistant "Replace with $replacement") { Find-OwnedElement $assistant 'Accept replacement' }
            }
        }
        Assert-EditorDraft $line
        Invoke-TestButton $button
        Assert-EditorEdit ($line.Replace($word, $replacement)) 2
        Write-Output "Passed $Editor replacement of '$word' with '$replacement' and one Undo."
    }
    $selection = 'Use teh box in order to go.'
    $actions = [ordered]@{
        Improve = @('Use the box to go.', 1)
        Proofread = @('Use the box in order to go.', 2)
        Shorten = @('Use teh box to go.', 2)
    }
    $selectionStart = $original.IndexOf($selection, [StringComparison]::Ordinal)
    $selectionEnd = $selectionStart + $selection.Length
    foreach ($action in $actions.Keys) {
        $expected, $remaining = $actions[$action]
        # Let the previous edit settle. The next selection may arrive without
        # a corresponding text change or accessibility notification.
        Start-Sleep -Milliseconds 650
        Assert-EditorDraft $line
        [InlineProbe]::Select($fixture.Id, $handle, $selectionStart, $selectionEnd)
        $arrow = Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' }
        if (!(Test-SampleActive) -or ![InlineProbe]::HasSelection($fixture.Id, $handle, $selectionStart, $selectionEnd)) {
            throw "The $Editor selection changed before opening $action."
        }
        Invoke-TestButton $arrow
        Invoke-LocalSelectionAction $action
        Wait-InlineResult "local $action preview" {
            $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
            if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $expected }
        } | Out-Null
        Assert-EditorDraft $line
        Invoke-TestButton (Wait-InlineResult 'accept selection' { Find-OwnedElement $assistant 'Accept' })
        Assert-EditorEdit ($line.Replace($selection, $expected)) $remaining
        Write-Output "Passed $Editor delayed selection $action, exact replacement and one Undo."
    }

    function Test-ParagraphImprove([string]$before, [int]$count) {
        Invoke-PanelButton 'Improve writing'
        Invoke-PanelButton 'Preview local fixes'
        Wait-InlineResult 'local paragraph preview' {
            $preview = Find-OwnedElement $assistant 'Suggested rewrite' -Edit
            if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $fixed }
        } | Out-Null
        Assert-EditorDraft $before
        Invoke-PanelButton 'Accept'
        Assert-EditorEdit $fixed 0 $before $count
    }
    Invoke-TestLauncher (Wait-EditorCount 3)
    if ($CheckDocumentActions -and !$rich) {
        # Use a disposable preference profile when exercising the document dismissal history.
        Invoke-PanelButton 'More actions'
        Invoke-PanelButton 'Dismiss all (3)'
        Wait-InlineResult 'document dismiss undo' { Find-OwnedElement $assistant 'Undo dismiss' } | Out-Null
        Assert-EditorDraft $line
        Invoke-PanelButton 'Undo dismiss'
        Wait-InlineResult 'all document categories restored' { Find-OwnedElement $assistant 'All (3)' } | Out-Null
        Assert-EditorDraft $line
        Write-Output 'Passed Notepad document Dismiss all and restoration without a text edit.'
        Invoke-PanelButton 'Spelling (1)'
        Invoke-PanelButton 'More actions'
        Invoke-PanelButton 'Go to text'
        Wait-InlineResult 'the precise spelling occurrence selected in Notepad' {
            if ((Test-SampleActive) -and $field.Current.HasKeyboardFocus) {
                $offset = $original.IndexOf('teh', [StringComparison]::Ordinal)
                [InlineProbe]::HasSelection($fixture.Id, $handle, $offset, $offset+3)
            }
        } | Out-Null
        Assert-EditorDraft $line
        if ($AppPath) {
            # The editor can expose the new selection before the worker has
            # verified it. Moving the caret now would invalidate that check.
            Wait-InlineResult 'verified document jump before moving the caret' {
                Select-String -LiteralPath "$folder/focus.tsv" -SimpleMatch 'ReviewDocumentJumped' -Quiet
            } | Out-Null
        }
        Write-Output 'Passed Go to text for the filtered spelling suggestion.'
        [InlineProbe]::Select($fixture.Id, $handle, $start+2, $start+2)
        Invoke-TestLauncher (Wait-EditorCount 3)
        Wait-InlineResult 'unfiltered document review' { Find-OwnedElement $assistant 'All (3)' } | Out-Null
        $batch = Find-OwnedElement $assistant 'Accept all (3)'
        if ($batch) {
            $batch.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Assert-EditorDraft $fixed
            Wait-InlineResult 'refreshed review after bulk correction' {
                (Find-OwnedElement $assistant 'Close TypeOn popup') -and !(Find-OwnedElement $assistant 'Accept all (3)')
            } | Out-Null
            Invoke-PanelButton 'Close TypeOn popup'
            Assert-EditorEdit $fixed 0
            Write-Output 'Passed Notepad document Accept all and single Undo.'
            Invoke-TestLauncher (Wait-EditorCount 3)
        } else {
            Write-Output 'Bulk acceptance unavailable on this Notepad host. No batch edit attempted.'
        }
    }
    Test-ParagraphImprove $line 3
    Write-Output "Passed $Editor paragraph Improve, launcher recovery and one Undo."

    # A single Accept rebuilds the open review from a fresh snapshot. Improve
    # must use that new text, and Undo must preserve the first correction.
    Invoke-TestLauncher (Wait-EditorCount 3)
    Assert-EditorDraft $line
    Invoke-PanelButton 'Accept'
    $firstEdit = $line.Replace('was', 'were')
    Assert-EditorDraft $firstEdit
    Test-ParagraphImprove $firstEdit 2
    Assert-EditorDraft $firstEdit
    [InlineProbe]::Undo($fixture.Id, $handle)
    Assert-EditorDraft $line
    [InlineProbe]::Select($fixture.Id, $handle, $start+2, $start+2)
    Wait-EditorCount 3 | Out-Null
    Write-Output "Passed $Editor launcher Accept, refreshed Improve and independent Undo for each edit."

    if (!$rich) { return }
    $offset = $original.IndexOf($tail) + 1
    [InlineProbe]::Select($fixture.Id, $handle, $offset, $offset)
    Wait-EditorCount 1 | Out-Null
    Move-ToWord 'do'
    Wait-InlineResult 'Copy for a word spanning two styles' { Find-OwnedElement $assistant 'Copy does' } | Out-Null
    if (Find-OwnedElement $assistant 'Accept replacement') { throw 'Mixed-format edit was offered.' }
    if ($CheckCopy) {
        & "$PSScriptRoot/Test-ResponseCopy.ps1" -Floating -ButtonId 'Copy does' -Expected 'does' -Failure 'The clipboard is unavailable. Try again.' -Success ''
    }
    Assert-EditorDraft $line
    Write-Output 'Passed copy-only fallback for a WordPad word spanning two styles.'
} catch {
    Write-Warning "Editor check failed before cleanup at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"
    throw
} finally {
    try {
        if ($AppPath -and $assistant -and !$assistant.HasExited) {
            $assistant.Kill()
            $assistant.WaitForExit()
        }
        if ($rich) { Close-WordPadSample } else { Close-NotepadSample }
    }
    finally {
        if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
        if ($dpi -ne [IntPtr]::Zero) { [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi) }
    }
}
