# Only inspect the window owned by the disposable process supplied by the caller.
function Wait-DraftDesk([Diagnostics.Process]$app) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $desk = $null
    $owner = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 400
        if ($app.HasExited) { throw "TypeOn exited with $($app.ExitCode)." }
        $desk = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -eq 'TypeOn Floating Popup' } | Select-Object -First 1
        if ($desk) { break }
    }
    if (!$desk) { throw 'The review window did not appear.' }
    return $desk
}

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

function Find-ReviewItemByName([string]$name, [string]$className) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $items = $desk.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
        foreach ($item in $items) {
            if ($item.Current.ClassName -eq $className -and $item.Current.IsEnabled) { return $item }
        }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt 5)
    throw "Missing $className named '$name'."
}

function Invoke-ReviewControl([string]$key) {
    $button = Find-ReviewControl $key
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 250
}

function Assert-AccessibleControl([string]$key, [string]$name, [switch]$Focused) {
    $control = Find-ReviewControl $key $name
    if (!$control.Current.IsKeyboardFocusable) { throw "$key does not support keyboard focus." }
    if ($Focused) {
        # WinUI queues focus after layout, which can run after the status text changes.
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (!$control.Current.HasKeyboardFocus) {
            if ($watch.ElapsedMilliseconds -ge 1500) { throw "$key did not receive focus." }
            Start-Sleep -Milliseconds 40
        }
    }
}

function Request-SettingsQuit {
    Invoke-ReviewControl OpenPreferences
    if (!$desk.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'QuitTypeOn'))) {
        $sections = Find-ReviewControl SettingsSection
        $expand = $sections.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $expand.Expand()
        $appearance = Find-ReviewItemByName 'Appearance and launcher' 'ComboBoxItem'
        $appearance.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $expand.Collapse()
    }
    Assert-AccessibleControl QuitTypeOn 'Quit TypeOn'
    Invoke-ReviewControl QuitTypeOn
}
