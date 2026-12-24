param([Parameter(Mandatory)][string]$AppPath)
# Disposable profile and synthetic credentials. Never press Test connection.
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Use-DesktopRuntime.ps1"
. "$PSScriptRoot/DraftProbe.ps1"
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$folder = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("TypeOn-api-" + [guid]::NewGuid()))).FullName
$options = @('--write','--qa-review-window','--qa-draft-only', ('"--preferences-dir=' + $folder + '\profile"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'))
function Get-ApiValue([string]$name) {
    (Find-ReviewControl $name).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
}
foreach ($stage in 'Save','Reopen') {
    $app = Start-Process -FilePath (Resolve-Path $AppPath).Path -WindowStyle Hidden -ArgumentList $options -PassThru
    try {
        $desk = Wait-DraftDesk $app
        Invoke-ReviewControl OpenConnections
        if ($stage -eq 'Save') {
            if ((Get-ApiValue ApiUrl).Current.Value -ne 'https://api.groq.com/openai/v1/chat/completions' -or
                (Get-ApiValue ApiModel).Current.Value -ne 'openai/gpt-oss-120b') { throw 'Missing Groq preset' }
            Invoke-ReviewControl ApiSave
            Find-ReviewControl ApiStatus 'Enter the API key' | Out-Null
            if (!(Find-ReviewControl ApiKey).Current.IsPassword) { throw 'Unmasked key field' }
            (Get-ApiValue ApiKey).SetValue('synthetic-test-only')
            Invoke-ReviewControl ApiSave
            Find-ReviewControl ApiStatus 'Now using Groq' | Out-Null
            (Get-ApiValue ApiModel).SetValue('another/model:latest')
            Invoke-ReviewControl ApiSave
            Find-ReviewControl ApiActive ('Active ' + [char]183 + ' api.groq.com ' + [char]183 + ' another/model:latest') | Out-Null
        }
        $active = Find-ReviewControl ApiActive 'Active'
        if (!$active.Current.Name.EndsWith('another/model:latest')) { throw 'Model not persisted' }
        if ($stage -eq 'Save') {
            (Get-ApiValue ApiModel).SetValue('second/model')
            Invoke-ReviewControl ApiAddModel
            Find-ReviewControl ApiStatus 'Model added' | Out-Null
            $pattern = [System.Windows.Automation.SelectionItemPattern]::Pattern
            foreach ($index in 1,0) {
                (Find-ReviewControl "DefaultAi$index").GetCurrentPattern($pattern).Select()
                $model = @('another/model:latest','second/model')[$index]
                Find-ReviewControl DefaultAiStatus ("Default saved " + [char]183 + " Groq " + [char]183 + " $model") | Out-Null
                foreach ($i in 0,1) {
                    $selected = (Find-ReviewControl "DefaultAi$i").GetCurrentPattern($pattern).Current.IsSelected
                    if ($selected -ne ($i -eq $index)) { throw 'Default selection must be exclusive' }
                }
            }
            Write-Output 'Passed adding a second model and switching the exclusive default twice.'
            Invoke-ReviewControl ApiDisable
            Find-ReviewControl ApiStatus 'Custom API disabled' | Out-Null
            foreach ($i in 0,1) {
                if ((Find-ReviewControl "DefaultAi$i").GetCurrentPattern($pattern).Current.IsSelected) {
                    throw 'Disabled provider remained selected'
                }
            }
            (Find-ReviewControl DefaultAi0).GetCurrentPattern($pattern).Select()
            Find-ReviewControl DefaultAiStatus 'Default saved' | Out-Null
            Invoke-ReviewControl OpenWritingTools
            Invoke-ReviewControl FreeDraftButton
            $picker = Find-ReviewControl WritingProvider
            $selection = $picker.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
            if (!$selection.Current.GetSelection()[0].Current.Name.EndsWith('another/model:latest')) { throw 'Wrong initial writer model' }
            (Get-ApiValue WritingPrompt).SetValue('Synthetic unsent brief')
            $expand = $picker.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expand.Expand()
            $second = Find-ReviewItemByName ('Groq ' + [char]183 + ' second/model') 'ComboBoxItem'
            $second.GetCurrentPattern($pattern).Select()
            $expand.Collapse()
            if (!$selection.Current.GetSelection()[0].Current.Name.EndsWith('second/model')) { throw 'Writer model did not change' }
            if ((Get-ApiValue WritingPrompt).Current.Value -ne 'Synthetic unsent brief') { throw 'Lost writer prompt' }
            (Get-ApiValue WritingPrompt).SetValue('')
            Invoke-ReviewControl WritingClose
            Write-Output 'Passed temporary writer model switch with prompt preserved.'
        }
        if ($stage -eq 'Reopen') {
            (Get-ApiValue ApiUrl).SetValue('https://other.example.test/v1/chat/completions')
            Invoke-ReviewControl ApiSave
            Find-ReviewControl ApiStatus 'Enter a new key' | Out-Null
            Invoke-ReviewControl ApiRemove
            Find-ReviewControl ApiStatus 'Connection removed' | Out-Null
            Find-ReviewControl ApiActive 'No custom API' | Out-Null
        }
        Request-SettingsQuit
        if (!$app.WaitForExit(10000)) { throw 'Disposable app did not quit' }
        Write-Output "Passed API profile $stage."
    } finally {
        if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
        $app.Dispose()
    }
}
