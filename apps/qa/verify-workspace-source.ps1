# Static checks only. Read XAML and C# as text without building or launching TypeOn.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../windows/WritingAssistant'
[xml]$window = Get-Content -LiteralPath (Join-Path $source 'MainWindow.xaml') -Raw -Encoding UTF8
[xml]$app = Get-Content -LiteralPath (Join-Path $source 'App.xaml') -Raw -Encoding UTF8
$code = (Get-ChildItem -LiteralPath $source -Filter 'MainWindow.*.cs' -File |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 }) -join [Environment]::NewLine

$names = @{}
foreach ($node in $window.SelectNodes('//*')) {
    $name = $node.GetAttribute('x:Name')
    if (!$name) { continue }
    if ($names.ContainsKey($name)) { throw "Duplicate XAML name $name" }
    $names[$name] = $node
}
$events = $window.SelectNodes('//@Click | //@SelectionChanged | //@SizeChanged')
foreach ($event in $events) {
    $method = [regex]::Escape($event.Value)
    if ($code -notmatch "\bvoid\s+$method\s*\(") { throw "Missing event handler $method" }
}
$controls = 'Button','HyperlinkButton','DropDownButton','ToggleButton','CheckBox','MenuFlyoutItem',
    'ToggleSwitch','ComboBox','TextBox','PasswordBox','ListView','Expander','ProgressBar'
$checked = 0
foreach ($node in $window.SelectNodes('//*')) {
    if ($node.LocalName -notin $controls) { continue }
    $name = $node.GetAttribute('x:Name')
    $label = 'AutomationProperties.Name','Content','Header','Text' |
        ForEach-Object { $node.GetAttribute($_) } | Where-Object { ![string]::IsNullOrWhiteSpace($_) }
    $childLabel = $node.SelectSingleNode('./*[local-name()="TextBlock" and normalize-space(@Text)]')
    $dynamic = $name -and $code -match ("\b" + [regex]::Escape($name) + '\.Content\s*=(?!=)')
    if (!$label -and !$childLabel -and !$dynamic) { throw "Missing control label in $($node.OuterXml)" }
    if ($node.GetAttribute('Content') -match '^\p{P}$' -and !$node.GetAttribute('AutomationProperties.Name')) {
        throw "Symbol button $name needs an accessible name"
    }
    $checked++
}
foreach ($name in 'FirstUsePage','ProofreadPage','ToolsPage','PreferencesPage','PrivacyPage','ConnectionsPage') {
    if ($names[$name].SelectNodes('.//*[@AutomationProperties.HeadingLevel="Level1"]').Count -ne 1) {
        throw "Expected one main heading on $name"
    }
}
foreach ($name in 'CheckingStatus','DocumentStatus','Result','InferenceStatus','ConnectionStatus','ShortcutStatus') {
    if ($names[$name].GetAttribute('AutomationProperties.LiveSetting') -ne 'Polite') {
        throw "Missing live status for $name"
    }
}
Write-Output "Checked $checked control labels, $($events.Count) handler references, page headings and live status attributes."

function Get-BrushLuminance([string]$Hex) {
    if ($Hex -notmatch '^#[a-fA-F0-9]{6}$') { throw "Expected an opaque RGB color, got $Hex" }
    $sum = 0
    $weights = 0.2126, 0.7152, 0.0722
    for ($i = 0; $i -lt 3; $i++) {
        $value = [Convert]::ToInt32($Hex.Substring(1 + 2 * $i, 2), 16) / 255.0
        $linear = if ($value -le 0.04045) { $value / 12.92 } else { [Math]::Pow(($value + 0.055) / 1.055, 2.4) }
        $sum += $weights[$i] * $linear
    }
    return $sum
}

$themes = @{}
foreach ($theme in $app.SelectNodes('//*[local-name()="ResourceDictionary.ThemeDictionaries"]/*')) {
    $brushes = @{}
    foreach ($brush in $theme.SelectNodes('./*[local-name()="SolidColorBrush"]')) {
        $brushes[$brush.GetAttribute('x:Key')] = $brush.GetAttribute('Color')
    }
    $themes[$theme.GetAttribute('x:Key')] = $brushes
}
foreach ($match in [regex]::Matches($window.OuterXml + $app.OuterXml, '\{ThemeResource (TypeOn\w+)\}')) {
    $key = $match.Groups[1].Value
    foreach ($theme in 'Light','Default','HighContrast') {
        if (!$themes[$theme][$key]) { throw "Missing $key in $theme" }
    }
    if ($themes.HighContrast[$key] -notmatch '^\{ThemeResource SystemColor') {
        throw "Expected a Windows system color for high contrast $key"
    }
}
$editor = $names.Sample
foreach ($theme in 'Light','Default') {
    $colors = $themes[$theme]
    $surface = $editor.GetAttribute('Background') -replace '^\{ThemeResource (\w+)\}$','$1'
    $outline = $editor.GetAttribute('BorderBrush') -replace '^\{ThemeResource (\w+)\}$','$1'
    foreach ($pair in @(@($outline, $surface, 3), @('TypeOnBrand', $surface, 4.5),
            @('TypeOnBrand','TypeOnCanvas',4.5), @('TypeOnBrand','TypeOnInset',4.5),
            @('TypeOnOnBrand','TypeOnBrand',4.5))) {
        $fg, $bg, $minimum = $pair
        $a = Get-BrushLuminance $colors[$fg]
        $b = Get-BrushLuminance $colors[$bg]
        $ratio = ([Math]::Max($a, $b) + 0.05) / ([Math]::Min($a, $b) + 0.05)
        if ($ratio -lt $minimum) { throw "$theme $fg against $bg falls below $minimum" }
        Write-Output ("{0} {1} against {2} {3:N2} to 1" -f $theme,$fg,$bg,$ratio)
    }
}

# Check the resources actually used by the popup styles. Testing the palette
# alone cannot detect a control that overrides a brush with a fixed color.
$popupStyles = @{
    PopupPanelStyle = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
    PopupInputStyle = @{Background='TypeOnSurface';Foreground='TextFillColorPrimaryBrush';PlaceholderForeground='TextFillColorSecondaryBrush'}
    PopupSuggestionStyle = @{Background='TypeOnInset';Foreground='TypeOnBrand'}
    PopupDividerStyle = @{Background='TypeOnStroke'}
    FloatingCard = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
    BrandTileStyle = @{Background='TypeOnBrand'}
    BrandGlyphStyle = @{Foreground='TypeOnOnBrand'}
    PagePrimaryButtonStyle = @{Background='TypeOnBrand';Foreground='TypeOnOnBrand'}
    WorkspaceDialogStyle = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
    MenuFlyoutPresenter = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
    FlyoutPresenter = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
    ToolTip = @{Background='TypeOnSurface';BorderBrush='TypeOnStroke'}
}
$seen = @{}
foreach ($style in $app.SelectNodes('//*[local-name()="Style"]')) {
    $key = $style.GetAttribute('x:Key')
    if (!$key) { $key = $style.GetAttribute('TargetType') }
    if (!$popupStyles.ContainsKey($key)) { continue }
    foreach ($property in $popupStyles[$key].Keys) {
        $setter = $style.SelectSingleNode("./*[local-name()='Setter' and @Property='$property']")
        $resource = $popupStyles[$key][$property]
        if (!$setter -or $setter.GetAttribute('Value') -cne "{ThemeResource $resource}") {
            throw "$key.$property should follow $resource."
        }
    }
    $seen[$key] = $true
}
foreach ($key in $popupStyles.Keys) {
    if (!$seen[$key]) { throw "Missing popup style $key." }
}
Write-Output "Checked theme bindings for $($seen.Count) popup styles."
