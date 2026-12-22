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
function Test-WritingPromptFront($prompt) {
    if (!$prompt -or !$prompt.Current.HasKeyboardFocus) { return $false }
    $rect = $prompt.Current.BoundingRectangle
    if ($rect.IsEmpty) { return $false }
    $front = [InlineProbe]::GetForegroundWindow()
    $point = New-Object InlineProbe+Point
    $point.Y = $rect.Top + $rect.Height / 2
    foreach ($fraction in 0.1,0.5,0.9) {
        $point.X = $rect.Left + $rect.Width * $fraction
        if ([InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($point),2) -ne $front) { return $false }
    }
    return $prompt.Current.HasKeyboardFocus -and [InlineProbe]::GetForegroundWindow() -eq $front
}
function Test-WritingDotPaint($point) {
    if ([Windows.Forms.SystemInformation]::HighContrast) {
        $mark = [Drawing.ColorTranslator]::ToWin32([Drawing.SystemColors]::WindowText)
        return [InlineProbe]::MarkerPainted($assistant.Id, $point, $mark)
    }
    # BGR COLORREF values mirror the Light and Default TypeOnBrand brushes.
    if ($theme -eq 'Light') { return [InlineProbe]::MarkerPainted($assistant.Id, $point, 0x576800) }
    if ($theme -eq 'Dark') { return [InlineProbe]::MarkerPainted($assistant.Id, $point, 0xc1e273) }
    return [InlineProbe]::MarkerPainted($assistant.Id, $point, 0x576800) -or
        [InlineProbe]::MarkerPainted($assistant.Id, $point, 0xc1e273)
}
function Invoke-WritingControl([string]$id) {
    if ($id -in 'WritingEdit','WritingIdeas','WritingShorter','WritingPrevious','WritingAlternative','WritingManual' -and
        !(Find-WritingControl $id) -and (Find-WritingControl 'WritingMore')) {
        Invoke-WritingControl 'WritingMore'
    }
    $item = Get-WritingControl $id
    $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Get-Value($el) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Set-Value($el,[string]$value) { $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value) }
