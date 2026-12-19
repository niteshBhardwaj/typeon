# Shared by the native test editor and T3. Only inspect the TypeOn process owned by the test.
function Find-WritingControl([string]$id) {
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $key = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner)) {
        $el = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $key)
        if ($el -and $el.Current.IsEnabled -and !$el.Current.IsOffscreen) { return $el }
    }
}
function Get-WritingControl([string]$id) {
    Wait-InlineResult $id { Find-WritingControl $id }
}
function Invoke-WritingControl([string]$id) {
    $item = Get-WritingControl $id
    $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Get-Value($el) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Set-Value($el,[string]$value) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value) }
