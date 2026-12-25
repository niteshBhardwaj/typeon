param([Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$CheckCorner,
    [switch]$CheckDisplayDrag,
    [ValidateRange(0,100)][int]$ClarityCycles = 0,
    [switch]$CheckCopy,
    [switch]$CheckSnippet,
    [switch]$CheckStaleSnippet,
    [string]$AppPath,
    [string]$CustomFixture,
    [switch]$CheckSourceLanguage,
    [switch]$CheckStreamActions,
    [switch]$CheckRewriteOptions,
    [switch]$CheckTranslationScroll,
    [switch]$CheckMoreMenu,
    [switch]$CheckPriorityFixes,
    [switch]$CheckOfflineAsk,
    [switch]$CaptureSelection,
    [switch]$CheckOfflineCustom,
    [ValidateSet('System','Dark','Light')][string]$Theme = 'System',
    [string]$EditorPath)

# Windows PowerShell 5.1. Drive only a disposable TypeOn instance and its native test editor.
$ErrorActionPreference = 'Stop'
if ($CheckOfflineAsk -and (!$CheckPriorityFixes -or $CustomFixture)) { throw 'Offline Ask requires the local priority fixes scenario.' }
if ($CheckStaleSnippet) { $CheckSnippet = $true }
if ($CheckDisplayDrag -and ($CheckCorner -or $CheckSnippet -or $CustomFixture)) {
    throw 'Run display dragging with the full inline review scenario.'
}
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
Add-Type -AssemblyName System.Windows.Forms

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
if (!$EditorPath) { $EditorPath = "$root/WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe" }
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances and test editors before the inline check.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$profilePath = (New-Item -ItemType Directory -Path (Join-Path $folder 'profile')).FullName
if ($AppPath -and $CustomFixture) { throw 'Choose a packaged app or a custom fixture, not both.' }
$appPath = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    "$root/WritingAssistant/$runtime/WritingAssistant.exe"
}
if ($CustomFixture -and $CheckOfflineCustom) { throw 'Run the offline and simulated provider scenarios separately.' }
if ($CheckRewriteOptions -and !$CustomFixture) { throw 'Use the isolated CustomSelection fixture for preview options.' }
if ($CheckSourceLanguage -and !$CustomFixture) { throw 'Source recovery requires the isolated CustomSelection fixture.' }
if ($CheckTranslationScroll -and !$CustomFixture) { throw 'Use the isolated CustomSelection fixture for translation.' }
if ($CheckStreamActions -and (!$CustomFixture -or $CheckSourceLanguage)) { throw 'Run stream checks separately using CustomSelection.' }
if ($CustomFixture) {
    $appPath = (Resolve-Path -LiteralPath $CustomFixture).Path
    $patched = Join-Path (Split-Path (Split-Path $appPath)) 'MainWindow.SelectionTools.cs'
    if (!(Test-Path -LiteralPath $patched) -or !(Select-String -LiteralPath $patched -SimpleMatch 'Local custom fixture' -Quiet)) {
        throw 'Use the disposable CustomSelection build.'
    }
    @(
        @{ action=6; name='Slow edit'; prompt='Delayed request.' }
        @{ action=6; name='Plain language'; prompt='Use short sentences.' }
        @{ action=1; name='Rephrase' }
    ) | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'selection-tabs.json') -Encoding ascii
    if ($CheckTranslationScroll -or $CheckRewriteOptions) {
        '[]' | Set-Content -LiteralPath (Join-Path $profilePath 'selection-tabs.json') -Encoding ascii
    } elseif ($CheckStreamActions) {
        @(@{ action=5; name='Tone' }, @{ action=4; name='Shorten' }) |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'selection-tabs.json') -Encoding ascii
    }
}
if ($CheckOfflineCustom -or $CheckMoreMenu) {
    $tabs = @(5,0,1,2,3,4 | ForEach-Object { @{ action=$_; name='Built-in' } })
    $tabs += @{ action=6; name='Plain language'; prompt='Use short sentences.' }
    $tabs | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'selection-tabs.json') -Encoding ascii
}
@{ mode = $Theme } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'appearance.json') -Encoding ascii
if ($CheckSnippet) {
    $snippets = New-Item -ItemType Directory -Path (Join-Path $profilePath 'snippets')
    $sample = @{ id=[guid]::NewGuid().ToString(); name='Greeting'; keyword='hello'; template='there'; version=1 }
    ConvertTo-Json -InputObject @($sample) | Set-Content -LiteralPath "$snippets/local.json" -Encoding ascii
}
$options = @('--qa-test-editor-only', ('"--preferences-dir=' + $folder + '\profile"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
function Save-SelectionImage($button, $name, [switch]$IncludeMenu) {
    if (!$CaptureSelection) { return }
    Start-Sleep -Milliseconds 650
    $bounds = $button.Current.BoundingRectangle
    $point = New-Object InlineProbe+Point
    $point.X = [int]($bounds.Left + 10)
    $point.Y = [int]($bounds.Top + 10)
    $rootWindow = [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($point),2)
    $element = [Windows.Automation.AutomationElement]::FromHandle($rootWindow)
    if ($element.Current.ProcessId -ne $assistant.Id) { throw 'Popup obscured.' }
    $rect = $element.Current.BoundingRectangle
    if (!('SelectionImage' -as [type])) { Add-Type 'using System; using System.Runtime.InteropServices; public static class SelectionImage { [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags); }' }
    $image = New-Object Drawing.Bitmap ([int]$rect.Width),([int]$rect.Height)
    $graphics = $null
    try {
        $graphics = [Drawing.Graphics]::FromImage($image)
        if ($IncludeMenu) {
            # A WinUI flyout has its own HWND. Only capture inside the test editor.
            $editor = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
            if (!$editor.Current.BoundingRectangle.Contains($rect) -or !(Find-OwnedElement $assistant 'Shorten')) {
                throw 'Menu is outside the test editor.'
            }
            $graphics.CopyFromScreen([int]$rect.Left,[int]$rect.Top,0,0,$image.Size)
        } else {
            $dc = $graphics.GetHdc()
            try { if (![SelectionImage]::PrintWindow($rootWindow,$dc,2)) { throw 'Capture failed.' } }
            finally { $graphics.ReleaseHdc($dc) }
        }
        $image.Save("$folder/$name.png",[Drawing.Imaging.ImageFormat]::Png)
    } finally {
        if ($graphics) { $graphics.Dispose() }
        $image.Dispose()
    }
}

$assistant = $fixture = $null
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor = New-Object InlineProbe+Point
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
try {
    $assistant = Start-Process -FilePath $appPath -WindowStyle Hidden -ArgumentList $options -PassThru
    $ready = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $trace) -or !(Select-String -LiteralPath $trace -SimpleMatch 'FloatingLauncherShown' -Quiet)) {
        if ($assistant.HasExited -or $ready.Elapsed.TotalSeconds -gt 20) { throw 'The test launcher did not start.' }
        Start-Sleep -Milliseconds 100
    }
    $editorArgs = @('--review-fixture')
    if ($ClarityCycles) { $editorArgs += '--wide-fields' }
    $fixture = Start-Process -FilePath $EditorPath -ArgumentList $editorArgs -PassThru
    $field = Wait-InlineResult 'Draft A' { Find-OwnedElement $fixture 'Draft A' }
    $other = Wait-InlineResult 'Draft B' { Find-OwnedElement $fixture 'Draft B' }
    if ($CaptureSelection -and $CheckTranslationScroll) {
        $fixture.Refresh()
        $editor = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
        $editor.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState(
            [Windows.Automation.WindowVisualState]::Maximized)
    }
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $neighbor = $other.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $before = $neighbor.Current.Value
    $text = [char]::ConvertFromUtf32(0x1f600) + ' I am try to fix teh app in order to go.'
    # UI Automation can leave the child edit HWND in the foreground. Activate its root last.
    $field.SetFocus()
    $fixture.Refresh()
    [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
    Wait-InlineResult 'the test editor owning keyboard focus' {
        $fixture.MainWindowHandle -eq [InlineProbe]::GetForegroundWindow() -and $field.Current.HasKeyboardFocus
    } | Out-Null
    if ($CheckRewriteOptions) {
        $text = 'We need to make a decision about the launch date by Friday so we can let the team know.'
        $value.SetValue($text)
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        Invoke-SelectionOption 'Improve'
        function Wait-Rewrite($expected) {
            Wait-InlineResult 'improvement preview' {
                $p = Find-OwnedElement $assistant 'Suggested text' -Edit
                $p -and $p.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $expected
            } | Out-Null
        }
        Wait-Rewrite 'We need to choose a launch date by Friday so we can update the team.'
        $replace = Wait-InlineResult 'Replace' { Find-OwnedElement $assistant 'Replace' }
        Save-SelectionImage $replace 'improve'
        $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
        if ($preview.Current.BoundingRectangle.Height -lt 42) { throw 'The wrapped Improve preview is clipped.' }
        $switch = Find-SelectionControl 'SelectionShowChanges'
        Invoke-TestButton $switch
        Wait-InlineResult 'improvement diff' { Find-SelectionControl 'SelectionChanges' } | Out-Null
        Save-SelectionImage $replace 'improve-changes'
        Invoke-TestButton (Wait-InlineResult 'failed retry' { Find-OwnedElement $assistant 'Try again' })
        Wait-InlineResult 'timeout after retry' {
            Select-String -LiteralPath $trace -SimpleMatch 'SelectionImprovePreviewRejected' -Quiet
        } | Out-Null
        if (!(Find-SelectionControl 'SelectionChanges') -or !(Find-OwnedElement $assistant 'Replace')) {
            throw 'Failed retry lost the prior Improve comparison or its action.'
        }
        Invoke-TestButton $switch
        Wait-Rewrite 'We need to choose a launch date by Friday so we can update the team.'
        Invoke-TestButton (Wait-InlineResult 'new version' { Find-OwnedElement $assistant 'Try again' })
        Wait-Rewrite 'We need to set a launch date by Friday so we can inform the team.'
        Invoke-SelectionOption 'Rephrase'
        $first = Wait-InlineResult 'first version' { Find-SelectionControl 'SelectionVersion1' }
        $second = Wait-InlineResult 'second version' { Find-SelectionControl 'SelectionVersion2' }
        $pattern = [Windows.Automation.SelectionItemPattern]::Pattern
        if (!$first.GetCurrentPattern($pattern).Current.IsSelected -or $second.GetCurrentPattern($pattern).Current.IsSelected) {
            throw 'Expected only the first rephrasing to start selected.'
        }
        Save-SelectionImage $second 'rephrase'
        Invoke-TestButton $second
        Wait-InlineResult 'second version chosen' {
            $second.GetCurrentPattern($pattern).Current.IsSelected -and !$first.GetCurrentPattern($pattern).Current.IsSelected
        } | Out-Null
        Save-SelectionImage $second 'rephrase-second'
        Invoke-TestButton (Wait-InlineResult 'retry rephrasing' { Find-OwnedElement $assistant 'Try again' })
        $cancelRetry = Wait-InlineResult 'cancel retry' { Find-OwnedElement $assistant 'Cancel' }
        if ((Find-OwnedElement $assistant 'Replace') -or (Find-OwnedElement $assistant 'Copy')) {
            throw 'Incomplete retry offered an edit.'
        }
        Invoke-TestButton $cancelRetry
        Wait-InlineResult 'restored second choice' {
            $option = Find-SelectionControl 'SelectionVersion2'
            $option -and $option.GetCurrentPattern($pattern).Current.IsSelected
        } | Out-Null
        Start-Sleep -Milliseconds 2400
        $second = Find-SelectionControl 'SelectionVersion2'
        if (!$second -or !$second.GetCurrentPattern($pattern).Current.IsSelected) { throw 'Late retry overwrote the selected version.' }
        Write-Output 'Passed retry timeout, retained comparison, cancelled retry, late reply and selected version recovery.'
        # Only the isolated fixture exposes this ID. Never invoke the normal Copy button.
        $simulatedCopy = Wait-InlineResult 'offline copy sink' { Find-SelectionControl 'FixtureSelectionCopy' }
        $simulatedCopy.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-InlineResult 'selected version received by simulated Copy' {
            Find-OwnedElement $assistant 'Copied.' -TextBlock
        } | Out-Null
        if ($value.Current.Value -cne $text -or !$second.GetCurrentPattern($pattern).Current.IsSelected) {
            throw 'Simulated Copy changed the editor or selected option.'
        }
        Write-Output 'Passed Copy of the recovered second version with an in-memory sink.'
        $replace = Wait-InlineResult 'Replace chosen text' { Find-OwnedElement $assistant 'Replace' }
        $replace.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-InlineResult 'applied second option' {
            $value.Current.Value -ceq 'To keep the team informed, we need to set a launch date by Friday.'
        } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or isolation failed.' }
        if (@(Select-String -LiteralPath $trace -SimpleMatch 'SelectionImproveRequested').Count -ne 3 -or
            @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionRephraseRequested').Count -ne 2) { throw 'Unexpected request count.' }
        Write-Output "Passed $Theme Improve, diff, retry, Rephrase choice, Replace, Undo and editor isolation."
        return
    }
    if ($CheckPriorityFixes) {
        $prefix = [char]::ConvertFromUtf32(0x1f600) + ' Keep teh. '
        $text = $prefix + 'We was ready. Use teh the box at teh present time.'
        $value.SetValue($text)
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $prefix.Length, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        $fix = Wait-InlineResult 'automatic local fixes' { Find-OwnedElement $assistant 'Apply fixes' }
        $switch = Wait-InlineResult 'Show changes' { Find-SelectionControl 'SelectionShowChanges' }
        $toggle = $switch.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        $clean = Find-OwnedElement $assistant 'Suggested text' -Edit
        if ($toggle.Current.ToggleState -ne 'Off' -or !$clean -or
            $clean.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne 'We were ready. Use the box now.') {
            throw 'Expected a clean preview before comparison.'
        }
        Save-SelectionImage $fix 'selection'
        $toggle.Toggle()
        Wait-InlineResult 'tracked fixes' {
            $changes = Find-SelectionControl 'SelectionChanges'
            $changes -and $changes.Current.Name -ceq "Original: $($text.Substring($prefix.Length)). Corrected: We were ready. Use the box now."
        } | Out-Null
        Save-SelectionImage $fix 'tracked'
        $toggle.Toggle()
        Wait-InlineResult 'back to clean preview' { Find-OwnedElement $assistant 'Suggested text' -Edit } | Out-Null
        if ($value.Current.Value -cne $text) { throw 'Preview changed the original.' }
        # UIA toggling the switch can put focus on the popup. Verify the
        # command against its own automation element before applying.
        $fix.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-InlineResult 'selected fixes applied' {
            $value.Current.Value -ceq ($prefix + 'We were ready. Use the box now.')
        } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or isolation failed.' }
        Write-Output "Passed $Theme priority preview, selected fixes only, neighbor and Undo."
        if ($CheckOfflineAsk) {
            [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $prefix.Length, $text.Length)
            Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
            Invoke-SelectionOption 'Ask'
            $box = Wait-InlineResult 'offline question' { Find-OwnedElement $assistant 'Ask about this selection' -Edit }
            $inputValue = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            $inputValue.SetValue('What was corrected?')
            $connect = Wait-InlineResult 'connection guidance' { Find-OwnedElement $assistant 'Open Connections' }
            Wait-InlineResult 'offline question guidance' {
                Find-OwnedElement $assistant 'Save your question before opening Connections. Sending requires an AI connection.' -TextBlock
            } | Out-Null
            Save-SelectionImage $connect 'offline-ask'
            if (!$box.Current.HasKeyboardFocus -or $inputValue.Current.Value -ne 'What was corrected?' -or
                (Find-OwnedElement $assistant 'Send') -or (Find-OwnedElement $assistant 'Accept') -or
                (Find-OwnedElement $assistant 'Copy') -or (Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested' -Quiet) -or
                $value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) {
                throw 'Offline Ask lost input, exposed an unsafe action or changed the editor.'
            }
            Write-Output "Passed $Theme offline Ask input, connection guidance and unchanged editors."
        }
        return
    }
    if ($CheckMoreMenu) {
        $text = 'Deliver 12 units before Friday.'
        $value.SetValue($text)
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
        Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' } | Out-Null
        if (!$field.Current.HasKeyboardFocus) { throw 'Editor lost focus.' }
        [Windows.Forms.SendKeys]::SendWait('^+{F9}')
        function MenuKey($name, $key) {
            Wait-InlineResult "focus on $name" {
                $item = Find-OwnedElement $assistant $name
                $item -and $item.Current.HasKeyboardFocus
            } | Out-Null
            [Windows.Forms.SendKeys]::SendWait($key)
        }
        foreach ($label in 'Tone','Improve','Rephrase') { MenuKey $label '{TAB}' }
        MenuKey 'More' '{ENTER}'
        $custom = Wait-InlineResult 'custom menu action' { Find-OwnedElement $assistant 'Plain language' }
        Save-SelectionImage $custom 'custom-menu'
        MenuKey 'Translate' '{DOWN}'
        MenuKey 'Ask' '{DOWN}'
        MenuKey 'Proofread' '{DOWN}'
        MenuKey 'Shorten' '{END}'
        MenuKey 'Plain language' '{HOME}'
        MenuKey 'Translate' '{ESC}'
        Wait-InlineResult 'menu closed' { !(Find-OwnedElement $assistant 'Shorten') } | Out-Null
        MenuKey 'More' '{ESC}'
        Wait-InlineResult 'editor restored' { $field.Current.HasKeyboardFocus } | Out-Null
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Menu edited a field.' }
        Write-Output "Passed $Theme custom menu, arrow navigation, Home, End, Escape and focus restoration."
        return
    }
    if ($CheckTranslationScroll) {
        $text = 'Deliver 12 units before Friday.'
        $value.SetValue($text)
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        $more = Wait-InlineResult 'More' { Find-OwnedElement $assistant 'More' }
        Invoke-SelectionOption 'Tone'
        Save-SelectionImage $more 'initial'
        Invoke-TestButton $more
        $shorten = Wait-SelectionMenuButton 'Shorten'
        Save-SelectionImage $shorten 'more'
        $proof = (Find-OwnedElement $assistant 'Proofread').Current.BoundingRectangle
        if ($shorten.Current.BoundingRectangle.Top -lt $proof.Bottom -or !(Find-OwnedElement $assistant 'Diplomatic')) {
            throw 'More did not open vertically above the existing tone view.'
        }
        if ($CaptureSelection) {
            $item = $shorten.Current.BoundingRectangle
            $hover = New-Object InlineProbe+Point
            $hover.X = [int]($item.Left+$item.Width/2)
            $hover.Y = [int]($item.Top+$item.Height/2)
            [InlineProbe]::Hover($fixture.Id,$assistant.Id,[InlineProbe]::WindowFromPoint($hover),$hover.X,$hover.Y)
            Save-SelectionImage $more 'tone-menu' -IncludeMenu
        }
        Invoke-TestButton $shorten
        Wait-InlineResult 'Shorten from the menu' {
            Select-String -LiteralPath $trace -SimpleMatch 'SelectionShortenFirstText' -Quiet
        } | Out-Null
        Invoke-TestButton $more
        Wait-InlineResult 'More during streaming' { Find-OwnedElement $assistant 'Proofread' } | Out-Null
        Wait-InlineResult 'preview completed beneath More' { Find-OwnedElement $assistant 'Accept' } | Out-Null
        if (!(Find-OwnedElement $assistant 'Proofread') -or
            @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionShortenRequested').Count -ne 1) {
            throw 'Streaming dismissed More or duplicated the request.'
        }
        Invoke-TestButton $more
        Wait-InlineResult 'dismiss More' { !(Find-OwnedElement $assistant 'Shorten') } | Out-Null
        Invoke-SelectionOption 'Translate'
        $picker = Wait-InlineResult 'language' { Find-SelectionControl 'SelectionLanguage' }
        Save-SelectionImage $picker 'translate'
        Test-TranslationWheel $picker
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Scrolling edited a field.' }
        Write-Output "Passed $Theme open and closed wheel, visible scrolling, explicit translation and unchanged editors."
        return
    }
    if ($CheckStreamActions) {
        $text = 'Deliver 12 units before Friday.'
        $value.SetValue($text)
        foreach ($action in 'Tone','Shorten') {
            [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
            Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
            $picker = Wait-InlineResult 'selection model picker' { Find-SelectionControl 'SelectionAiModel' }
            $selection = $picker.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
            if ($selection.Current.GetSelection()[0].Current.Name -ne 'First test model') { throw 'Selection did not start on default model.' }
            Invoke-TestButton (Wait-InlineResult $action { Find-OwnedElement $assistant $action })
            if ($action -eq 'Tone') {
                $expand = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
                $expand.Expand()
                $other = Wait-InlineResult 'second model' {
                    $name = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Second test model')
                    $picker.FindFirst([Windows.Automation.TreeScope]::Descendants, $name)
                }
                $other.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                $expand.Collapse()
                if ($selection.Current.GetSelection()[0].Current.Name -ne 'Second test model') { throw 'Selection override failed.' }
                (Wait-InlineResult 'Direct' { Find-OwnedElement $assistant 'Direct' }).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Wait-InlineResult 'direct result' { $picker.Current.ItemStatus -eq 'Model used Second test model' } | Out-Null
                Wait-InlineResult 'independent direct assessment' {
                    Find-OwnedElement $assistant ('Direct ' + [char]183 + ' Detected: Direct') -TextBlock
                } | Out-Null
                (Wait-InlineResult 'Friendly' { Find-OwnedElement $assistant 'Friendly' }).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            }
            Wait-InlineResult "$action first text" {
                Select-String -LiteralPath $trace -SimpleMatch "Selection${action}FirstText" -Quiet
            } | Out-Null
            if (!(Find-OwnedElement $assistant 'Cancel') -or (Find-OwnedElement $assistant 'Accept') -or
                (Find-OwnedElement $assistant 'Copy') -or $value.Current.Value -cne $text) { throw 'Unsafe partial preview.' }
            $expectedModel = if ($action -eq 'Tone') { 'Second test model' } else { 'First test model' }
            Wait-InlineResult "$action model label" {
                $picker.Current.ItemStatus -eq "Model used $expectedModel"
            } | Out-Null
            if ($action -eq 'Tone') {
                # The simulated provider only adds Please. Do not echo the target preset as the detected tone.
                Wait-InlineResult 'neutral result despite requested friendly tone' {
                    Find-OwnedElement $assistant ('Friendly ' + [char]183 + ' Detected: Neutral') -TextBlock
                } | Out-Null
                Save-SelectionImage (Find-OwnedElement $assistant 'Accept') 'tone'
            }
            else { Save-SelectionImage (Find-OwnedElement $assistant 'Accept') 'shorten' }
            $accept = Wait-InlineResult 'accept result' { Find-OwnedElement $assistant 'Accept' }
            # Choosing a model moves focus from the editor into the WinUI island.
            if ($action -eq 'Tone') { $accept.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
            else { Invoke-TestButton $accept }
            $expected = if ($action -eq 'Tone') { 'Please deliver 12 units before Friday.' } else { 'Deliver 12 before Friday.' }
            Wait-InlineResult "$action applied" { $value.Current.Value -ceq $expected } | Out-Null
            [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
            if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or isolation failed.' }
            Write-Output "Passed $Theme $action streaming, action gating, model label, acceptance and Undo."
        }
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        Invoke-SelectionOption 'Ask'
        $question = Wait-InlineResult 'focused selection question' {
            $box = Find-OwnedElement $assistant 'Ask about this selection' -Edit
            if ($box -and $box.Current.HasKeyboardFocus) { $box }
        }
        function Send-QuestionKey($key) {
            $front = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow())
            if ($front.Current.ProcessId -ne $assistant.Id -or !$question.Current.HasKeyboardFocus) {
                throw 'Question lost focus. No input sent.'
            }
            [Windows.Forms.SendKeys]::SendWait($key)
        }
        $inputValue = $question.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $inputValue.SetValue('How many units?')
        Wait-InlineResult 'Send' { Find-OwnedElement $assistant 'Send' } | Out-Null
        foreach ($line in 1..5) {
            Send-QuestionKey '+{ENTER}'
            Wait-InlineResult 'multiline question' {
                if (Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested' -Quiet) { throw 'Shift+Enter sent a question.' }
                [regex]::Matches($inputValue.Current.Value, '\r\n|\r|\n').Count -eq $line
            } | Out-Null
        }
        Send-QuestionKey '{ENTER}'
        Wait-InlineResult 'answer model' { Find-OwnedElement $assistant 'Model used Local answer fixture' -TextBlock } | Out-Null
        Save-SelectionImage (Find-OwnedElement $assistant 'Copy') 'ask-multiline'
        $answer = Find-OwnedElement $assistant 'Suggested text' -Edit
        if ($answer.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne '12 units.' -or
            (Find-OwnedElement $assistant 'Accept') -or !(Find-OwnedElement $assistant 'Copy') -or
            $value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Unsafe or incorrect answer.' }
        Write-Output 'Passed Ask focus, question, selected context and copy-only answer.'
        if (!$question.Current.HasKeyboardFocus) { throw 'Ask returned keyboard focus to the original editor.' }
        $inputValue.SetValue('Delayed question')
        $send = Wait-InlineResult 'Send after editing answer' { Find-OwnedElement $assistant 'Send' }
        if (Find-OwnedElement $assistant 'Copy') { throw 'Editing left the previous answer available.' }
        $send.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $cancel = Wait-InlineResult 'cancel delayed answer' {
            if ($question.Current.HasKeyboardFocus -and
                @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested').Count -eq 2) {
                Find-OwnedElement $assistant 'Cancel'
            }
        }
        $cancel.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-InlineResult 'retry after cancel' { Find-OwnedElement $assistant 'Send' } | Out-Null
        if ($inputValue.Current.Value -ne 'Delayed question') { throw 'Cancel lost the question.' }
        $inputValue.SetValue('How many units?')
        Wait-InlineResult 'ready to retry' { Find-OwnedElement $assistant 'Send' } | Out-Null
        Send-QuestionKey '{ENTER}'
        Wait-InlineResult 'retried answer' { Find-OwnedElement $assistant 'Model used Local answer fixture' -TextBlock } | Out-Null
        Save-SelectionImage (Find-OwnedElement $assistant 'Copy') 'ask'
        Start-Sleep -Milliseconds 2100
        $answer = Find-OwnedElement $assistant 'Suggested text' -Edit
        if ($answer.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne '12 units.' -or
            !$question.Current.HasKeyboardFocus -or $value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before -or
            @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested').Count -ne 3) {
            throw 'Unexpected late answer, focus change, duplicate request or editor change.'
        }
        Write-Output 'Passed Shift+Enter, Enter, retained question focus, cancel, retry and late answer rejection.'
        $inputValue.SetValue('Delayed question')
        Wait-InlineResult 'edit request enabled' { Find-OwnedElement $assistant 'Send' } | Out-Null
        Send-QuestionKey '{ENTER}'
        Wait-InlineResult 'fourth request in progress' {
            $question.Current.HasKeyboardFocus -and
                @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested').Count -eq 4
        } | Out-Null
        $inputValue.SetValue('An unsent follow-up')
        Wait-InlineResult 'editing cancelled the pending request' { Find-OwnedElement $assistant 'Send' } | Out-Null
        Start-Sleep -Milliseconds 2100
        if ($inputValue.Current.Value -ne 'An unsent follow-up' -or (Find-OwnedElement $assistant 'Copy') -or
            (Find-OwnedElement $assistant 'Suggested text' -Edit) -or
            @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionAskRequested').Count -ne 4) {
            throw 'Edited question was sent or a stale answer was displayed.'
        }
        Send-QuestionKey '{ESC}'
        Wait-InlineResult 'Escape restored editor focus' {
            $field.Current.HasKeyboardFocus -and !(Find-OwnedElement $assistant 'Ask about this selection' -Edit)
        } | Out-Null
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Ask changed the editor.' }
        Write-Output 'Passed editing during a delayed request, no implicit send, Escape and editor isolation.'
        return
    }
    if ($CheckSourceLanguage) {
        $text = 'A sunny day in a quiet park.'
        $value.SetValue($text)
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        Invoke-TestButton (Wait-InlineResult 'Rephrase' { Find-OwnedElement $assistant 'Rephrase' })
        $picker = Wait-InlineResult 'source language picker' { Find-SelectionControl 'SelectionSourceLanguage' }
        $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $english = Wait-InlineResult 'US English' {
            $name = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'English (United States)')
            $picker.FindFirst([Windows.Automation.TreeScope]::Descendants, $name)
        }
        $english.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        # The picker can leave focus in the TypeOn island. Invoke the verified
        # UIA button directly instead of expecting the original editor to own focus.
        $retry = Wait-InlineResult 'explicit source retry' { Find-OwnedElement $assistant 'Retry with this language' }
        $retry.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $preview = Wait-InlineResult 'recovered preview' { Find-OwnedElement $assistant 'Suggested text' -Edit }
        if ($preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne 'A quiet park on a sunny day.' -or
            $value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Unexpected retry text or edit.' }
        Write-Output 'PASS source recovery, explicit English retry and untouched editors'
        return
    }
    if ($ClarityCycles) {
        $sentence = 'The lab is located in Paris and is also referred to as HQ.'
        $lead = 'Use teh box. '
        $alternate = 'The lab is in Paris and is also referred to as HQ.'
        $minimum = -1
        $value.SetValue($lead + $sentence)
        for ($cycle=1; $cycle -le $ClarityCycles; $cycle++) {
            $paint = Wait-InlineResult "two marks in cycle $cycle" {
                $lines = Get-Content -LiteralPath $trace -Tail 70
                $entry = $lines -match "\tAnalysisPublished\t.*\t4,7;$($lead.Length),$($lead.Length + $sentence.Length)\t" | Select-Object -Last 1
                if ($entry) {
                    $rev = [long]($entry -split "\t")[1]
                    if ($rev -gt $minimum) {
                        $painted = $lines -match "\t$rev\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
                        if ($painted -and ($painted -split "\t")[6] -match ';') { $painted }
                    }
                }
            }
            $minimum = [long]($paint -split "\t")[1]
            $marks = ($paint -split "\t")[6] -split ';'
            if ($marks.Count -ne 2) { throw 'Expected two distinct visible marks.' }
            foreach ($i in 0,1) {
                $x,$y,$width,$height = [int[]]($marks[$i] -split ',')
                [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$width/2, $y+$height/2, $false)
                $choice = if ($i) { $alternate } else { 'the' }
                $button = Wait-InlineResult "suggestion in cycle $cycle" { Find-OwnedElement $assistant "Replace with $choice" }
            }
            if (!$field.Current.HasKeyboardFocus) { throw 'Hover took focus.' }
            Invoke-TestButton $button
            Wait-InlineResult 'only the clarity sentence was edited' { $value.Current.Value -ceq ($lead + $alternate) } | Out-Null
            Wait-InlineResult 'confirmed edit before Undo' {
                @(Select-String -LiteralPath $trace -SimpleMatch 'ReviewApplied').Count -eq $cycle
            } | Out-Null
            [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
            Wait-InlineResult 'restored both issues' { $value.Current.Value -ceq ($lead + $sentence) } | Out-Null
            [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, 0, 0)
            if ($neighbor.Current.Value -cne $before) { throw 'A neighboring field changed.' }
        }
        $retargets = @(Select-String -LiteralPath $trace -SimpleMatch 'ReviewPointerRetargeted').Count
        if (!$retargets) { throw 'No retarget was tested.' }
        Write-Output "PASS $ClarityCycles spelling-to-clarity hover changes, alternate inserts and Undo, $retargets in-place card changes"
        return
    }
    if ($CheckSnippet) {
        $handle = [IntPtr]$field.Current.NativeWindowHandle
        $baseline = @(Select-String -LiteralPath $trace -Pattern "\tCaptured\t$($fixture.Id)\t").Count
        $value.SetValue('Hello ')
        Wait-InlineResult 'initial snippet draft' {
            @(Select-String -LiteralPath $trace -Pattern "\tCaptured\t$($fixture.Id)\t").Count -gt $baseline
        } | Out-Null
        Start-Sleep -Milliseconds 350
        $box = $field.Current.BoundingRectangle
        [InlineProbe]::Move($fixture.Id, $fixture.Id, $handle, $box.Right-12, $box.Y+$box.Height/2, $true)
        Wait-InlineResult 'caret at end of greeting' { [InlineProbe]::HasSelection($fixture.Id, $handle, 6, 6) } | Out-Null
        [InlineProbe]::TypeSnippetTrigger($fixture.Id, $handle, 6)
        $insert = Wait-InlineResult 'literal snippet picker' { Find-OwnedElement $assistant 'Insert snippet' }
        if ($CheckStaleSnippet) {
            [InlineProbe]::Select($fixture.Id, $handle, 1, 4)
            if (![InlineProbe]::HasSelection($fixture.Id, $handle, 1, 4)) { throw 'Selection did not change.' }
        }
        Invoke-TestButton $insert
        if ($CheckStaleSnippet) {
            Wait-InlineResult 'copy fallback after a changed selection' { Find-OwnedElement $assistant 'Copy snippet' } | Out-Null
            if ($value.Current.Value -cne 'Hello \' -or $neighbor.Current.Value -cne $before) {
                throw 'A stale picker changed a draft.'
            }
            Write-Output 'Passed changed-selection rejection and Copy fallback without modifying the clipboard.'
            return
        }
        Wait-InlineResult 'snippet expansion' {
            if (Select-String -LiteralPath $trace -SimpleMatch 'SnippetStale' -Quiet) {
                $caret = [InlineProbe]::HasSelection($fixture.Id, $handle, 7, 7)
                $all = [InlineProbe]::HasSelection($fixture.Id, $handle, 0, 7)
                throw "Stale snippet. Focus=$($field.Current.HasKeyboardFocus), caret=$caret, all=$all."
            }
            $value.Current.Value -ceq 'Hello there'
        } | Out-Null
        Wait-InlineResult 'confirmed insertion' { Select-String -LiteralPath $trace -SimpleMatch 'SnippetApplied' -Quiet } | Out-Null
        [InlineProbe]::Undo($fixture.Id, $handle)
        Wait-InlineResult 'restored snippet trigger' { $value.Current.Value -ceq 'Hello \' } | Out-Null
        if ($neighbor.Current.Value -cne $before) { throw 'Snippet changed the other draft.' }
        Write-Output 'Passed literal snippet picker, insertion, one Undo and second-draft isolation.'
        return
    }
    $value.SetValue($text)
    $cases = [ordered]@{ 'try' = 'trying'; 'teh' = 'the'; 'in order to' = 'to' }
    $offsets = ($cases.Keys | ForEach-Object {
        $start = $text.IndexOf($_, [StringComparison]::Ordinal)
        '{0},{1}' -f $start,($start + $_.Length)
    }) -join ';'
    $minimumRevision = -1
    $index = 0
    foreach ($original in $cases.Keys) {
        $replacement = $cases[$original]
        $paint = Wait-InlineResult 'three underlines on the current draft' {
            if (!(Test-Path -LiteralPath $trace)) { return $false }
            $lines = Get-Content -LiteralPath $trace
            $analysis = $lines -match "\tAnalysisPublished\t.*\t$offsets\t" | Select-Object -Last 1
            if ($analysis) {
                $revision = [long]($analysis -split "\t")[1]
                if ($revision -gt $minimumRevision) {
                    $lines -match "\t$revision\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
                }
            }
        }
        $parts = $paint -split "\t"
        $minimumRevision = [long]$parts[1]
        $segments = $parts[6] -split ';'
        if ($segments.Count -ne 3) { throw 'Expected three distinct underline rectangles.' }
        $x,$y,$w,$h = [int[]]($segments[$index] -split ',')
        [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
        $choice = Wait-InlineResult "replacement for $original" { Find-OwnedElement $assistant "Replace with $replacement" }
        $button = if ($index -eq 1) { $choice } else {
            Wait-InlineResult "enabled Accept for $original" {
                if (Find-OwnedElement $assistant "Replace with $replacement") { Find-OwnedElement $assistant 'Accept replacement' }
            }
        }
        if ($index -eq 0) {
            Invoke-TestButton (Wait-InlineResult 'inline explanation' { Find-OwnedElement $assistant 'Explain this fix' })
            Invoke-TestButton (Wait-InlineResult 'collapse inline explanation' { Find-OwnedElement $assistant 'Hide explanation' })
            $move = Wait-InlineResult 'move suggestion aside' { Find-OwnedElement $assistant 'Move aside' }
            $originalPosition = $move.Current.BoundingRectangle
            Invoke-TestButton $move
            $back = Wait-InlineResult 'suggestion beside the marked text' {
                $control = Find-OwnedElement $assistant 'Move back'
                if ($control -and !$control.Current.IsOffscreen -and
                    [Math]::Abs($control.Current.BoundingRectangle.Top - $originalPosition.Top) -gt 2) { $control }
            }
            if (!$field.Current.HasKeyboardFocus -or $value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) {
                throw 'Repositioning the card changed focus or text.'
            }
            Invoke-TestButton $back
            Wait-InlineResult 'restore suggestion position' {
                $control = Find-OwnedElement $assistant 'Move aside'
                $control -and [Math]::Abs($control.Current.BoundingRectangle.Top - $originalPosition.Top) -le 2
            } | Out-Null
            Write-Output 'Passed moving the card aside and back with editor focus and both drafts intact.'
            $button = Wait-InlineResult 'accept after explanation' { Find-OwnedElement $assistant 'Accept replacement' }
            Write-Output 'Passed inline explanation and collapse without moving editor focus.'
        }
        if ($original -eq 'teh') {
            Invoke-TestButton (Wait-InlineResult 'explain spelling' { Find-OwnedElement $assistant 'Explain this fix' })
            Wait-InlineResult 'inline dictionary action' {
                $dictionary = Find-OwnedElement $assistant 'Add to personal dictionary'
                $dictionary -and !$dictionary.Current.IsOffscreen -and $dictionary.Current.IsEnabled
            } | Out-Null
            Invoke-TestButton (Wait-InlineResult 'collapse spelling' { Find-OwnedElement $assistant 'Hide explanation' })
            $button = Wait-InlineResult 'spelling choice after explanation' { Find-OwnedElement $assistant "Replace with $replacement" }
            Write-Output 'Passed visible inline dictionary action without adding a word.'
        }
        Invoke-TestButton $button
        $expected = $text.Replace($original, $replacement)
        Wait-InlineResult 'exact correction' { $value.Current.Value -ceq $expected } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or draft isolation failed.' }
        Write-Output "Passed hover, popup, replacement and one Undo for '$original'."
        $index++
    }
    if ($CheckCorner) {
        # Move only our disposable editor. Put the first character near both
        # edges so the arrow must move below the selected line.
        Add-Type -AssemblyName System.Windows.Forms
        $fixture.Refresh()
        $window = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
        $work = [Windows.Forms.Screen]::FromHandle($fixture.MainWindowHandle).WorkingArea
        $move = $window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)
        $origin = $window.Current.BoundingRectangle
        $box = $field.Current.BoundingRectangle
        $move.Move($origin.Left + $work.Left + 3 - $box.Left, $origin.Top + $work.Top + 3 - $box.Top)
        $text = $text.Substring($text.IndexOf('I am', [StringComparison]::Ordinal))
        $value.SetValue($text)
        $field.SetFocus()
        # EM_SETSEL can omit a selection event after the text change settles.
        Start-Sleep -Milliseconds 650
    }
    $start = $text.IndexOf('I am', [StringComparison]::Ordinal)
    $improved = 'I am trying to fix the app to go.'
    if ($CustomFixture) {
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $text.Length)
        Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
        function Invoke-CustomTab([string]$label) {
            $tab = Wait-InlineResult $label { Find-OwnedElement $assistant $label }
            if ($tab.Current.HelpText -cne "Send this selection and the $label instructions to ChatGPT for a preview.") {
                throw "Missing custom tab destination for $label."
            }
            Invoke-TestButton $tab
        }
        foreach ($attempt in 1..2) {
            Invoke-CustomTab 'Slow edit'
            if ($env:TYPEON_QA_SLOW_SELECTION -eq '1') {
                Wait-InlineResult 'elapsed feedback' {
                    Find-OwnedElement $assistant 'Preparing Custom preview (2s). You can cancel.' -TextBlock
                } | Out-Null
                Write-Output 'Passed elapsed time and cancellation guidance before first text.'
            }
            Wait-InlineResult 'streamed custom preview' {
                @(Get-Content -LiteralPath $trace | Where-Object { $_ -match '\tSelectionCustomFirstText\t' }).Count -ge $attempt
            } | Out-Null
            if ($env:TYPEON_QA_STALLED_SELECTION -eq '1') {
                Wait-InlineResult 'stalled stream feedback' {
                    Find-OwnedElement $assistant 'Waiting for more text. You can cancel.' -TextBlock
                } | Out-Null
                if ((Find-OwnedElement $assistant 'Accept') -or (Find-OwnedElement $assistant 'Copy') -or
                    !(Find-OwnedElement $assistant 'Cancel')) { throw 'Unsafe actions during a stalled reply.' }
                Wait-InlineResult 'stream resumed' {
                    @(Select-String -LiteralPath $trace -SimpleMatch 'SelectionCustomStreamTextUpdated').Count -ge $attempt -and
                        (Find-OwnedElement $assistant ("Preview in progress" + [char]0x2026) -TextBlock)
                } | Out-Null
                Write-Output 'Passed stalled preview, safe actions and resumed streaming.'
            }
            if ((Find-OwnedElement $assistant 'Accept') -or (Find-OwnedElement $assistant 'Copy')) {
                throw 'Partial reply exposed an edit action.'
            }
            if ($attempt -eq 1) {
                Invoke-TestButton (Wait-InlineResult 'Cancel' { Find-OwnedElement $assistant 'Cancel' })
                Wait-InlineResult 'cancelled status' { Find-OwnedElement $assistant 'Request cancelled.' -TextBlock } | Out-Null
            }
        }
        Invoke-CustomTab 'Plain language'
        Wait-InlineResult 'new custom result' { Find-OwnedElement $assistant 'Accept' } | Out-Null
        Start-Sleep -Milliseconds 2450
        $preview = Wait-InlineResult 'completed preview' { Find-OwnedElement $assistant 'Suggested text' -Edit }
        if ($preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $improved -or
            $value.Current.Value -cne $text) { throw 'Stale custom reply or unsolicited edit.' }
        Invoke-TestButton (Wait-InlineResult 'accept custom result' { Find-OwnedElement $assistant 'Accept' })
        Wait-InlineResult 'custom selection only' { $value.Current.Value -ceq ($text.Substring(0, $start) + $improved) } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Custom Undo or isolation failed.' }
        Write-Output "Passed $Theme custom instructions, streaming, cancellation, late replies, acceptance and one Undo."
        $timings = @(& "$PSScriptRoot/Measure-SelectionLatency.ps1" -Trace $trace | Where-Object Action -eq 'Custom')
        if ($timings.Count -ne 3 -or $timings[0].Outcome -ne 'Incomplete' -or
            $timings[1].Outcome -ne 'Incomplete' -or $timings[2].Outcome -ne 'PreviewReady' -or
            $null -eq $timings[2].FirstTextMs -or $timings[2].TotalMs -lt $timings[2].FirstTextMs) {
            throw 'Expected two interrupted requests and one complete streamed preview.'
        }
        foreach ($sample in $timings[0,1]) {
            if ($env:TYPEON_QA_SLOW_SELECTION -eq '1' -and $sample.FirstTextMs -lt 4000) { throw 'First text delay missing.' }
            if ($env:TYPEON_QA_STALLED_SELECTION -eq '1' -and $sample.MaxStreamGapMs -lt 5000) { throw 'Stream pause missing.' }
        }
        $timings | Export-Csv -LiteralPath "$folder/selection-timing.csv" -NoTypeInformation
        return
    }
    $actions = [ordered]@{
        Improve = $improved
        Proofread = 'I am trying to fix the app in order to go.'
        Shorten = 'I am try to fix teh app to go.'
    }
    foreach ($action in $actions.Keys) {
        $expected = $actions[$action]
        [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $text.Length)
        $arrow = Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' }
        $arrowBounds = $arrow.Current.BoundingRectangle
        Invoke-TestButton $arrow
        if ($action -eq 'Improve' -and $Theme -ne 'System' -and ![Windows.Forms.SystemInformation]::HighContrast) {
            $first = Wait-InlineResult 'themed toolbar' { Find-OwnedElement $assistant 'Tone' }
            Save-SelectionImage $first 'toolbar'
            $expectedSurface = if ($Theme -eq 'Dark') { 0x2b211b } else { 0xffffff }
            Wait-InlineResult "$Theme selection surface" {
                $rect = $first.Current.BoundingRectangle
                $point = New-Object InlineProbe+Point
                $point.X = $rect.Left + $rect.Width / 2
                $point.Y = $rect.Top + $rect.Height / 2
                $windowHandle = [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($point),2)
                # Sample the left gutter. Above the tabs is the tinted local fixes button.
                $point.X = $rect.Left - [math]::Round(8 * [InlineProbe]::GetDpiForWindow($windowHandle) / 96)
                [InlineProbe]::MarkerPainted($assistant.Id, $point, $expectedSurface)
            } | Out-Null
            Write-Output "Passed $Theme selection toolbar surface."
        }
        if ($CheckCorner) {
            $first = Wait-InlineResult 'first action' { Find-OwnedElement $assistant 'Improve' }
            $actionBounds = $first.Current.BoundingRectangle
            if ($arrowBounds.Left -gt $work.Left + $arrowBounds.Width -or
                $arrowBounds.Top -lt $field.Current.BoundingRectangle.Top -or
                $actionBounds.Top -lt $arrowBounds.Bottom) {
                throw "Expected the arrow below the first line and above the actions. Arrow $arrowBounds, first action $actionBounds."
            }
            Write-Output "Corner arrow $arrowBounds cleared first action $actionBounds."
        }
        if ($action -eq 'Improve') {
            # Automatic fixes take precedence over the default Tone tab.
            Wait-InlineResult 'first automatic fixes' { Find-OwnedElement $assistant 'Apply fixes' } | Out-Null
            Invoke-TestButton (Wait-InlineResult 'tone tab' { Find-OwnedElement $assistant 'Tone' })
            Wait-InlineResult 'available tone presets' { Find-OwnedElement $assistant 'Diplomatic' } | Out-Null
            if ($CheckOfflineCustom) {
                Invoke-TestButton (Wait-InlineResult 'More actions' { Find-OwnedElement $assistant 'More' })
                $custom = Wait-SelectionMenuButton 'Plain language'
                if ($custom.Current.HelpText -cne 'Connect an AI provider to use this custom tab.') { throw 'Missing connection guidance.' }
                Invoke-TestButton $custom
                Wait-InlineResult 'custom connection prompt' { Find-OwnedElement $assistant 'Open Connections' } | Out-Null
                if ((Find-OwnedElement $assistant 'Accept') -or (Find-OwnedElement $assistant 'Copy') -or $value.Current.Value -cne $text) {
                    throw 'Disconnected custom action exposed an edit or changed text.'
                }
                Write-Output 'Passed disconnected custom action under More.'
            }
            Invoke-SelectionOption 'Translate'
            Wait-InlineResult 'offline translation prompt' { Find-OwnedElement $assistant 'Open Connections' } | Out-Null
            if ((Find-OwnedElement $assistant 'Accept') -or $value.Current.Value -cne $text) {
                throw 'Offline translation offered an edit or changed the draft.'
            }
            Write-Output 'Passed tone choices and offline translation prompt without editing or connecting.'
        }
        Invoke-LocalSelectionAction $action
        if ($action -eq 'Proofread') {
            $switch = Wait-InlineResult 'proofread comparison' { Find-SelectionControl 'SelectionShowChanges' }
            $switch.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        }
        Wait-InlineResult "exact $action preview" {
            if ($action -eq 'Proofread') {
                $changes = Find-SelectionControl 'SelectionChanges'
                return $changes -and $changes.Current.Name -ceq "Original: $($text.Substring($start)). Corrected: $expected"
            }
            $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
            if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $expected }
        } | Out-Null
        if ($CheckCopy) {
            & "$PSScriptRoot/Test-ResponseCopy.ps1" -Floating -ButtonId Copy -Expected $expected -Failure 'The clipboard is unavailable. Try again.' -Success 'Copied.'
            if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw "$action Copy changed a draft." }
        }
        $label = if ($action -eq 'Improve') { 'Replace' } else { 'Accept' }
        $apply = Wait-InlineResult 'Accept selection' { Find-OwnedElement $assistant $label }
        if ($action -eq 'Proofread') { $apply.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
        else { Invoke-TestButton $apply }
        Wait-InlineResult 'updated selection only' { $value.Current.Value -ceq ($text.Substring(0, $start) + $expected) } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Selection Undo or draft isolation failed.' }
        Write-Output "Passed selection arrow, $action, exact preview, replacement, preserved prefix and one Undo."
    }

    if ($CheckCorner) {
        if (Get-Content -LiteralPath $trace | Where-Object { $_ -match '\tReadAttempt\t' -and ($_ -split "\t")[3] -ne $fixture.Id }) {
            throw 'A read targeted a process outside the fixture.'
        }
        return
    }

    # Ctrl+Shift+F9 should move keyboard focus into the selection island.
    Add-Type -AssemblyName System.Windows.Forms
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $text.Length)
    Wait-InlineResult 'arrow for keyboard selection' { Find-OwnedElement $assistant 'Open writing tools for selection' } | Out-Null
    if (![Windows.Automation.Automation]::Compare($field, [Windows.Automation.AutomationElement]::FocusedElement)) {
        throw 'The fixture lost focus before the selection shortcut.'
    }
    [Windows.Forms.SendKeys]::SendWait('^+{F9}')
    $firstLabel = if ($CheckOfflineCustom) { 'Tone' } else { 'Improve' }
    $secondLabel = if ($CheckOfflineCustom) { 'Improve' } else { 'Rephrase' }
    Wait-InlineResult 'keyboard focus on first tab' {
        $tone = Find-OwnedElement $assistant $firstLabel
        $tone -and $tone.Current.HasKeyboardFocus
    } | Out-Null
    [Windows.Forms.SendKeys]::SendWait('{TAB}')
    Wait-InlineResult 'keyboard focus on second tab' {
        $improve = Find-OwnedElement $assistant $secondLabel
        $improve -and $improve.Current.HasKeyboardFocus
    } | Out-Null
    [Windows.Forms.SendKeys]::SendWait('{ESC}')
    Wait-InlineResult 'Escape returning to the original draft' { $field.Current.HasKeyboardFocus } | Out-Null
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Keyboard preview changed a draft.' }
    Write-Output 'Passed selection keyboard shortcut, Tab and Escape with both drafts intact.'

    # With a caret and no selection the launcher should preview the full paragraph.
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $start)
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $launcher = Wait-InlineResult 'the launcher with three suggestions' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } | Select-Object -First 1
    }
    # Drag only the disposable launcher and stay inside its bounds. Always release the mouse.
    $at = $launcher.Current.BoundingRectangle
    $point = New-Object InlineProbe+Point
    $point.X = $at.Left + $at.Width / 2
    $point.Y = $at.Top + $at.Height / 2
    $window = [IntPtr]$launcher.Current.NativeWindowHandle
    Wait-InlineResult 'uncovered launcher center' {
        [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($point), 2) -eq $window
    } | Out-Null
    [InlineProbe]::DragLauncher($fixture.Id, $assistant.Id, $window, $point)
    Wait-InlineResult 'new launcher position' {
        $moved = $launcher.Current.BoundingRectangle
        $moved.Left -eq $at.Left -and $moved.Top -gt ($at.Top + 10) -and $field.Current.HasKeyboardFocus
    } | Out-Null
    Write-Output 'Passed launcher drag along the screen edge without moving focus.'
    if ($CheckDisplayDrag) { Test-LauncherDisplays $launcher $window $field }
    Invoke-TestLauncher $launcher
    $originalByCategory = @{ Spelling = 'teh'; Conciseness = 'in order to'; Grammar = 'try' }
    $wording = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewWording')
    foreach ($category in 'Spelling','Conciseness','Grammar','All') {
        $count = if ($category -eq 'All') { 3 } else { 1 }
        $name = "$category ($count)"
        Invoke-PanelButton $name
        Wait-InlineResult "selected $category category" {
            $chip = Find-OwnedElement $assistant $name
            $chip -and $chip.Current.ItemStatus -eq 'Selected category'
        } | Out-Null
        # Consecutive single-result filters reuse a row. Verify the wording
        # itself has changed before proceeding to a different category.
        if ($count -eq 1) {
            $word = $originalByCategory[$category]
            $wanted = "$word $([char]0x2192) $($cases[$word])"
            Wait-InlineResult "fresh $category wording" {
                $panel = [Windows.Automation.AutomationElement]::RootElement.FindAll(
                    [Windows.Automation.TreeScope]::Children, $owner) |
                    Where-Object { $_.Current.Name -eq 'TypeOn Floating Popup' } | Select-Object -First 1
                if ($panel) {
                    $rows = $panel.FindAll([Windows.Automation.TreeScope]::Descendants, $wording)
                    $rows.Count -eq 1 -and !$rows[0].Current.IsOffscreen -and $rows[0].Current.Name -ceq $wanted
                }
            } | Out-Null
        }
    }
    Invoke-PanelButton 'Show full context'
    Wait-InlineResult 'original and revised context' {
        $panel = [Windows.Automation.AutomationElement]::RootElement.FindAll(
            [Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -eq 'TypeOn Floating Popup' } | Select-Object -First 1
        if ($panel) {
            $id = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::AutomationIdProperty, 'SuggestionContext')
            $context = $panel.FindFirst([Windows.Automation.TreeScope]::Descendants, $id)
            $context -and $context.Current.Name.Contains($text) -and $context.Current.Name.Contains('After')
        }
    } | Out-Null
    Invoke-PanelButton 'Show less'
    Write-Output 'Passed expand and collapse of original and revised context.'
    Invoke-PanelButton 'Explain this fix'
    Invoke-PanelButton 'Hide explanation'
    Invoke-PanelButton 'More actions'
    Invoke-PanelButton 'Fewer actions'
    if ($value.Current.Value -cne $text) { throw 'Browsing the review changed the draft.' }
    Write-Output 'Passed category filters, explanations and additional actions without editing.'
    Invoke-PanelButton 'Improve writing'
    Invoke-PanelButton 'Preview local fixes'
    $full = $text.Substring(0, $start) + $improved
    Wait-InlineResult 'full paragraph preview' {
        $preview = Find-OwnedElement $assistant 'Suggested rewrite' -Edit
        if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $full }
    } | Out-Null
    if ($CheckCopy) {
        & "$PSScriptRoot/Test-ResponseCopy.ps1" -Panel -ButtonId 'Copy rewrite' -Expected $full -Failure 'The clipboard is unavailable. Try again.' -Success 'Rewrite copied.'
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Copy rewrite changed a draft.' }
    }
    Invoke-PanelButton 'Accept'
    Wait-InlineResult 'updated paragraph' { $value.Current.Value -ceq $full } | Out-Null
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Paragraph Undo or draft isolation failed.' }
    Write-Output 'Passed launcher, Improve writing, full paragraph preview, replacement and one Undo.'
    Wait-InlineResult 'paragraph application in the trace' {
        Select-String -LiteralPath $trace -Pattern '\tImproveWritingApplied\t' -Quiet
    } | Out-Null
    Wait-InlineResult 'launcher restored after paragraph acceptance and Undo' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } |
            Select-Object -First 1
    } | Out-Null
    Write-Output 'Passed launcher recovery after paragraph acceptance and Undo.'

    # A full-sentence clarity card has a primary rewrite and a less extensive
    # alternative. Picking the second option must leave the next sentence alone.
    $sentence = 'The lab is located in Paris and is also referred to as HQ.'
    $suffix = ' We left.'
    $primary = 'The lab is in Paris and is also called HQ.'
    $alternative = 'The lab is in Paris and is also referred to as HQ.'
    $value.SetValue($sentence + $suffix)
    # Undo can trigger another capture of the same sentence after the first
    # paint. Wait for that revision to settle before acquiring UIA buttons.
    $settle = @{ revision = $null; timer = [Diagnostics.Stopwatch]::StartNew() }
    $paint = Wait-InlineResult 'stable sentence clarity underline' {
        $lines = Get-Content -LiteralPath $trace
        $analysis = $lines -match "	AnalysisPublished	.*	0,$($sentence.Length)	" | Select-Object -Last 1
        if ($analysis) {
            $revision = ($analysis -split "	")[1]
            if ($revision -ne $settle.revision) {
                $settle.revision = $revision
                $settle.timer.Restart()
            }
            if ($settle.timer.ElapsedMilliseconds -ge 550) {
                $lines -match "	$revision	UnderlinePainted	$($fixture.Id)	" | Select-Object -Last 1
            }
        }
    }
    $x,$y,$w,$h = [int[]]((($paint -split "	")[6] -split ';')[0] -split ',')
    [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
    Wait-InlineResult 'primary sentence rewrite' { Find-OwnedElement $assistant "Replace with $primary" } | Out-Null
    $option = Wait-InlineResult 'alternate sentence rewrite' { Find-OwnedElement $assistant "Replace with $alternative" }
    Invoke-TestButton $option
    Wait-InlineResult 'alternate rewrite with intact suffix' { $value.Current.Value -ceq ($alternative + $suffix) } | Out-Null
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne ($sentence + $suffix) -or $neighbor.Current.Value -cne $before) {
        throw 'Alternate rewrite Undo or draft isolation failed.'
    }
    Write-Output 'Passed sentence underline, both clarity options, alternate replacement and one Undo.'

    # Identical suggestions must target the hovered occurrence, even after
    # non-BMP text. Check the entire draft and the adjacent field after Undo.
    $repeated = [char]::ConvertFromUtf32(0x1f600) + ' Use teh box. Use teh box.'
    $first = $repeated.IndexOf('teh', [StringComparison]::Ordinal)
    $second = $repeated.LastIndexOf('teh', [StringComparison]::Ordinal)
    $value.SetValue($repeated)
    $paint = Wait-InlineResult 'two repeated spelling underlines' {
        $lines = Get-Content -LiteralPath $trace
        $analysis = $lines -match "\tAnalysisPublished\t.*\t$first,$($first+3);$second,$($second+3)\t" | Select-Object -Last 1
        if ($analysis) {
            $revision = ($analysis -split "\t")[1]
            $lines -match "\t$revision\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
        }
    }
    $segments = ($paint -split "\t")[6] -split ';'
    if ($segments.Count -ne 2) { throw 'Expected a rectangle for each repeated word.' }
    $x,$y,$w,$h = [int[]]($segments[1] -split ',')
    [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
    Invoke-TestButton (Wait-InlineResult 'second identical spelling choice' { Find-OwnedElement $assistant 'Replace with the' })
    $expected = $repeated.Remove($second, 3).Insert($second, 'the')
    Wait-InlineResult 'only the second spelling corrected' { $value.Current.Value -ceq $expected } | Out-Null
    $edit = [IntPtr]$field.Current.NativeWindowHandle
    if (!$field.Current.HasKeyboardFocus -or $neighbor.Current.Value -cne $before -or
        ![InlineProbe]::HasSelection($fixture.Id, $edit, ($second+3), ($second+3))) {
        throw 'Expected the caret immediately after the corrected occurrence and an unchanged neighbor.'
    }
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne $repeated -or $neighbor.Current.Value -cne $before) { throw 'Repeated-word Undo or isolation failed.' }
    Write-Output 'Passed second identical spelling correction after emoji, caret, isolation and one Undo.'

    # Dismissing one of two identical occurrences should repaint immediately,
    # even when a nonactivating hover card never moved keyboard focus.
    $value.SetValue('Use teh box. Carry teh bag.')
    $mark = Wait-InlineResult 'two marks for dismissal' {
        $line = Get-Content -LiteralPath $trace | Where-Object { $_ -match 'UnderlinePainted' } | Select-Object -Last 1
        if ($line -and ($line -split "\t")[6] -ne ($paint -split "\t")[6] -and (($line -split "\t")[6] -split ';').Count -eq 2 -and
            [long]($line -split "\t")[1] -gt [long]($paint -split "\t")[1]) { $line }
    }
    $boxes = ($mark -split "\t")[6] -split ';'
    $x,$y,$w,$h = [int[]]($boxes[0] -split ',')
    [InlineProbe]::Move($fixture.Id, $fixture.Id, $edit, $x+$w/2, $y+$h/2, $false)
    $dismiss = Wait-InlineResult 'dismiss first spelling' { Find-OwnedElement $assistant 'Dismiss' }
    $count = @(Get-Content -LiteralPath $trace).Count
    Invoke-TestButton $dismiss
    Wait-InlineResult 'only second spelling remains marked' {
        $line = Get-Content -LiteralPath $trace | Select-Object -Skip $count | Where-Object { $_ -match 'UnderlinePainted' } | Select-Object -Last 1
        $line -and ($line -split "\t")[6] -eq $boxes[1]
    } | Out-Null
    if ($value.Current.Value -cne 'Use teh box. Carry teh bag.') { throw 'Dismiss changed the text.' }
    Write-Output 'Passed immediate dismissal of only one repeated spelling underline.'

    # Grammar fixes at a sentence boundary and after a non-BMP prefix.
    foreach ($sample in @(
        @{ Text = ([char]::ConvertFromUtf32(0x1f4c5) + ' Does the meeting starts at noon?'); Original = 'starts'; Fix = 'start' }
        @{ Text = 'This features are not working.'; Original = 'This'; Fix = 'These' }
    )) {
        $offset = $sample.Text.IndexOf($sample.Original, [StringComparison]::Ordinal)
        $end = $offset + $sample.Original.Length
        $value.SetValue($sample.Text)
        $paint = Wait-InlineResult "grammar underline for $($sample.Original)" {
            $lines = Get-Content -LiteralPath $trace
            $analysis = $lines -match "\tAnalysisPublished\t.*\t$offset,$end\t" | Select-Object -Last 1
            if ($analysis) {
                $revision = ($analysis -split "\t")[1]
                $lines -match "\t$revision\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
            }
        }
        $x,$y,$w,$h = [int[]](($paint -split "\t")[6] -split ',')
        [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
        Invoke-TestButton (Wait-InlineResult 'grammar choice' { Find-OwnedElement $assistant "Replace with $($sample.Fix)" })
        $expected = $sample.Text.Replace($sample.Original, $sample.Fix)
        Wait-InlineResult 'exact grammar correction' { $value.Current.Value -ceq $expected } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $sample.Text -or $neighbor.Current.Value -cne $before) { throw 'Grammar Undo or isolation failed.' }
        Write-Output "Passed underline, hover, replacement and one Undo for '$($sample.Original)' to '$($sample.Fix)'."
    }
    $value.SetValue($text)

    # Alternate two drafts faster than the debounce interval. A result for
    # the previous field must never populate the final field's review.
    $otherDraft = 'Check teh document.'
    $other.SetFocus()
    $neighbor.SetValue($otherDraft)
    foreach ($turn in 1..6) {
        $field.SetFocus()
        Start-Sleep -Milliseconds 35
        $other.SetFocus()
        Start-Sleep -Milliseconds 35
    }
    $focusedLauncher = Wait-InlineResult 'single suggestion for Draft B' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*1 suggestion*' } |
            Select-Object -First 1
    }
    Invoke-TestLauncher $focusedLauncher
    Wait-InlineResult 'only the new draft spelling issue' {
        (Find-OwnedElement $assistant 'All (1)') -and (Find-OwnedElement $assistant "teh $([char]0x2192) the" -TextBlock)
    } | Out-Null
    # Mutate the editor behind the popup and verify the edit is revoked.
    $neighbor.SetValue('Check the document.')
    Wait-InlineResult 'stale review invalidated' {
        Find-OwnedElement $assistant 'The draft changed. Return to the editor and open a fresh suggestion.' -TextBlock
    } | Out-Null
    Invoke-PanelButton 'Close TypeOn popup'
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne 'Check the document.') {
        throw 'A stale correction changed one of the drafts.'
    }
    $neighbor.SetValue($before)
    $field.SetFocus()
    Write-Output 'Passed rapid draft changes and invalidation of a stale review.'

    # Exclude the live fixture through the same popup a user would use.
    $restoredLauncher = Wait-InlineResult 'three suggestions after returning to Draft A' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } |
            Select-Object -First 1
    }
    Invoke-TestLauncher $restoredLauncher
    Invoke-PanelButton 'More actions'
    Invoke-PanelButton "Exclude $($fixture.ProcessName)"
    Wait-InlineResult 'excluded editor with focus restored' {
        $field.Current.HasKeyboardFocus -and
            (Select-String -LiteralPath $trace -Pattern "\tExcluded\t$($fixture.Id)\t" -Quiet)
    } | Out-Null
    $saved = Get-Content -LiteralPath (Join-Path $folder 'exclusions.json') -Raw | ConvertFrom-Json
    if ($saved -notcontains "$($fixture.ProcessName).exe") { throw 'App exclusion did not persist.' }
    $changed = "$text Another teh."
    $value.SetValue($changed)
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $changed.Length, $changed.Length)
    Start-Sleep -Milliseconds 1200
    if ($assistant.HasExited -or !$field.Current.HasKeyboardFocus -or $value.Current.Value -cne $changed -or
        $neighbor.Current.Value -cne $before) { throw 'Excluded editor lost focus or changed unexpectedly.' }
    $afterSave = (Get-Content -LiteralPath $trace -Raw) -split '\tExclusionsSaved\t'
    if ($afterSave.Count -ne 2 -or $afterSave[1] -match '\t(ReadAttempt|UnderlinePainted|TraceDropped)\t') {
        throw 'Unexpected read, underline or incomplete trace after excluding the editor.'
    }
    Write-Output 'Passed immediate app exclusion with no reads or marks on subsequent editing.'
    $lines = Get-Content -LiteralPath $trace
    $events = @{
        ReviewKeyboardAccept = 0; ReviewAcceptDispatched = 7; ReviewApplied = 7; ImproveWritingApplied = 1
        SelectionImproveApplied = 1; SelectionProofreadApplied = 1; SelectionShortenApplied = 1
    }
    foreach ($eventName in $events.Keys) {
        if (@($lines -match ("\t" + $eventName + "\t")).Count -ne $events[$eventName]) {
            throw "Unexpected event count for $eventName."
        }
    }
    foreach ($line in $lines -match '\tReadAttempt\t') {
        if (($line -split "\t")[3] -ne $fixture.Id) { throw 'A read targeted a process outside the fixture.' }
    }
} finally {
    if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    if ($dpi -ne [IntPtr]::Zero) { [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi) }
    foreach ($process in $fixture,$assistant) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
}
