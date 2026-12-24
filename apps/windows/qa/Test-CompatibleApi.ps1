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
