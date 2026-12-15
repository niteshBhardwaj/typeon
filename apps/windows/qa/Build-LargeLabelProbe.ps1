param([Parameter(Mandatory)][string]$OutputDirectory)

& (Join-Path $PSScriptRoot 'Build-IsolatedWinUIFixture.ps1') -OutputDirectory $OutputDirectory -Scenario Labels
