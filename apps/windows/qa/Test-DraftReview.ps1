param([Parameter(Mandatory)][string]$AppPath,
    [ValidateSet('System', 'Light', 'Dark')][string]$Theme = 'System')

# Run against a disposable profile. Address only windows owned by the test process.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$testDir = Join-Path ([IO.Path]::GetTempPath()) ("TypeOn-review-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDir | Out-Null
$profilePath = Join-Path $testDir 'profile'
New-Item -ItemType Directory -Path $profilePath | Out-Null
@{ finished = $false } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'first-use.json') -Encoding ascii
@{ mode = $Theme } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profilePath 'appearance.json') -Encoding ascii
$arguments = @('--write', '--qa-review-window', '--qa-draft-only', ('"--preferences-dir=' + $testDir + '\profile"'),
    ('"--exclusions-file=' + $testDir + '\exclusions.json"'))
$app = Start-Process -FilePath (Resolve-Path -LiteralPath $AppPath).Path -WindowStyle Hidden -PassThru -ArgumentList $arguments
try {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $owner = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 400
        if ($app.HasExited) { throw "TypeOn exited with $($app.ExitCode)." }
        $desk = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -eq 'TypeOn Floating Popup' } | Select-Object -First 1
        if ($desk) { break }
    }
    if (!$desk) { throw 'The review window did not appear.' }

    function Find-ReviewControl([string]$key, [string]$expect = '') {
        $property = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
        $condition = [System.Windows.Automation.PropertyCondition]::new($property, $key)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            $control = $desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if ($control -and $control.Current.IsEnabled -and $control.Current.Name.StartsWith($expect)) {
                return $control
            }
            Start-Sleep -Milliseconds 180
        } while ($watch.Elapsed.TotalSeconds -lt 12)
        throw "Did not find $key with expected text '$expect'."
    }

    function Invoke-ReviewControl([string]$key) {
        $button = Find-ReviewControl $key
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 250
    }

    function Select-ReviewFilter([string]$key) {
        $filter = Find-ReviewControl $key
        $pattern = $filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $pattern.Toggle()
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while ($pattern.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
            if ($watch.Elapsed.TotalSeconds -ge 3) { throw "Filter $key did not become selected." }
            Start-Sleep -Milliseconds 60
        }
    }

    Invoke-ReviewControl FirstUseSampleButton
    Find-ReviewControl CheckingStatus 'Checking the built-in draft only' | Out-Null
    Find-ReviewControl Result '2 suggestions' | Out-Null
    function Assert-AccessibleControl([string]$key, [string]$name, [switch]$Focused) {
        $control = Find-ReviewControl $key $name
        if (!$control.Current.IsKeyboardFocusable) { throw "$key does not support keyboard focus." }
        if ($Focused -and !$control.Current.HasKeyboardFocus) { throw "$key did not receive focus." }
    }
    Assert-AccessibleControl Sample 'Your draft'
    Assert-AccessibleControl SampleSuggestionPicker 'Choose a suggestion'
    Assert-AccessibleControl PreviousDraftSuggestion 'Previous suggestion'
    Assert-AccessibleControl NextDraftSuggestion 'Next suggestion'
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling. replace teh with the' | Out-Null
    Assert-AccessibleControl JumpToSuggestions 'Review 2 suggestions'
    $expand = $desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'Expand workspace'))
    if ($expand -and !$expand.Current.IsOffscreen) {
        $initialWidth = $desk.Current.BoundingRectangle.Width
        $expand.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $compact = Find-ReviewControl PopupWidth 'Use compact view'
        $expandedWidth = $desk.Current.BoundingRectangle.Width
        if ($expandedWidth -le $initialWidth) { throw 'Expand workspace did not increase the window width.' }
        Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
        $compact.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Find-ReviewControl PopupWidth 'Expand workspace' | Out-Null
        Assert-AccessibleControl JumpToSuggestions 'Review 2 suggestions'
        if ($desk.Current.BoundingRectangle.Width -ne $initialWidth) { throw 'Compact view did not restore the original width.' }
        Write-Output "Passed workspace resize from $initialWidth to $expandedWidth pixels and back."
    } else {
        Write-Output 'Skipped workspace expansion because the control was unavailable.'
    }
    Select-ReviewFilter FilterGrammarSuggestions
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 1. Grammar. replace is with are' | Out-Null
    $shortcut = Find-ReviewControl JumpToSuggestions
    if ($shortcut.Current.Name -ne 'Review 1 suggestion') {
        throw "Grammar shows one suggestion, but the shortcut says '$($shortcut.Current.Name)'."
    }
    Invoke-ReviewControl JumpToSuggestions
    Assert-AccessibleControl FilterGrammarSuggestions 'Grammar' -Focused
    Select-ReviewFilter FilterStyleSuggestions
    Find-ReviewControl Result 'Nothing in this category' | Out-Null
    Assert-AccessibleControl JumpToSuggestions 'Review all suggestions'
    Invoke-ReviewControl JumpToSuggestions
    Assert-AccessibleControl FilterAllSuggestions 'All' -Focused
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
    Invoke-ReviewControl NextDraftSuggestion
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 2 of 2. Grammar. replace is with are' | Out-Null
    Invoke-ReviewControl PreviousDraftSuggestion
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 2. Spelling.' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion'
    Assert-AccessibleControl DismissDraftSuggestion 'Dismiss suggestion'
    Assert-AccessibleControl LocateDraftSuggestion 'Show '
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result 'All suggestions dismissed' | Out-Null
    Assert-AccessibleControl UndoDismissed 'Undo last dismissal' -Focused
    Assert-AccessibleControl RestoreDismissed 'Restore all dismissed suggestions'
    # The compact layout has a return link and a shortcut above the review.
    $return = $desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReturnToDraft'))
    if ($return -and $return.Current.IsEnabled -and $return.Current.IsKeyboardFocusable) {
        Invoke-ReviewControl ReturnToDraft
        Assert-AccessibleControl Sample 'Your draft' -Focused
        Assert-AccessibleControl JumpToSuggestions 'Review dismissed suggestions'
        Invoke-ReviewControl JumpToSuggestions
        Assert-AccessibleControl UndoDismissed 'Undo last dismissal' -Focused
    }
    Invoke-ReviewControl UndoDismissed
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 1 of 1. Grammar. replace is with are' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl DismissDraftSuggestion
    Find-ReviewControl Result 'All suggestions dismissed' | Out-Null
    Invoke-ReviewControl RestoreDismissed
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Find-ReviewControl DraftSuggestionPreview 'Suggestion 2 of 2. Grammar. replace is with are' | Out-Null
    Assert-AccessibleControl AcceptDraftSuggestion 'Accept suggestion' -Focused
    Invoke-ReviewControl AcceptAllSampleSuggestions
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    Invoke-ReviewControl UndoDraft
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Invoke-ReviewControl RedoDraft
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    $editor = (Find-ReviewControl Sample).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($editor.Current.Value.Trim() -ne 'Please attach the invoice. The files are ready.') { throw 'Unexpected edited draft.' }
    $editor.SetValue('It is late. do she needs help?')
    Find-ReviewControl Result '2 suggestions' | Out-Null
    Invoke-ReviewControl AcceptAllSampleSuggestions
    Find-ReviewControl Result 'No suggestions found' | Out-Null
    if ($editor.Current.Value.Trim() -cne 'It is late. Does she need help?') { throw 'Question edits did not compose.' }
    Invoke-ReviewControl UndoDraft
    Find-ReviewControl Result '2 suggestions' | Out-Null
    if ($editor.Current.Value.Trim() -cne 'It is late. do she needs help?') { throw 'Question edits did not undo together.' }
    $editor.SetValue('We was ready.')
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Invoke-ReviewControl OpenPreferences
    Assert-AccessibleControl SettingsSection 'Preferences section'
    Invoke-ReviewControl OpenConnections
    Assert-AccessibleControl ConnectTypeOnAccount 'Connect account'
    # Empty credentials must fail locally without changing the active profile.
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Enter the TypeOn service address' | Out-Null
    Assert-AccessibleControl SyncAddress 'TypeOn service address' -Focused
    $address = (Find-ReviewControl SyncAddress).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $address.SetValue('https://sync.example.test')
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Use 1 to 64' | Out-Null
    Assert-AccessibleControl AccountId 'Account ID' -Focused
    $account = (Find-ReviewControl AccountId).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $account.SetValue('fixture')
    Invoke-ReviewControl ConnectTypeOnAccount
    Find-ReviewControl ConnectionStatus 'Enter the full TypeOn access key' | Out-Null
    Assert-AccessibleControl AccessKey 'TypeOn access key' -Focused
    Find-ReviewControl ActiveAccount 'Using preferences stored on this device' | Out-Null
    Assert-AccessibleControl ConnectTypeOnAccount 'Connect account'
    Invoke-ReviewControl OpenProofread
    Find-ReviewControl Result '1 suggestion' | Out-Null
    Write-Output "Passed $Theme UI Automation names, keyboard focus, welcome, review, dismissal, restore, bulk accept, undo, redo, live checking, sign-in validation and navigation."
} finally {
    if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
}
