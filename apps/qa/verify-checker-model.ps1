#requires -Version 7.5
# Compile only the managed contracts and worker in memory. No project,
# native library, external document, preference store or service is loaded.
$ErrorActionPreference = 'Stop'
$engine = Join-Path $PSScriptRoot '../windows/WritingAssistant.Engine'
$shared = Join-Path $PSScriptRoot '../../shared/preferences'

function Get-ContractTypes([string]$Path, [string[]]$Names) {
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($Path))
    foreach ($diagnostic in $tree.GetDiagnostics()) {
        if ($diagnostic.Severity -eq 'Error') { throw $diagnostic.ToString() }
    }
    $scope = $tree.GetRoot().Members[0]
    $types = $scope.Members | Where-Object { !$Names -or $_.Identifier.ValueText -in $Names }
    "namespace $($scope.Name) {"
    $types | ForEach-Object { $_.ToString() }
    '}'
}
$code = @(
    '#nullable enable'
    'using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq;'
    'using System.Net.Http; using System.Text; using System.Text.Json; using System.Text.RegularExpressions;'
    'using System.Threading; using System.Threading.Channels; using System.Threading.Tasks;'
    'using TypeOn.Guides; using TypeOn.Preferences;'
    Get-ContractTypes "$shared/PreferenceState.cs"
    Get-ContractTypes "$shared/PreferenceSync.cs" 'PreferenceAccount'
    Get-ContractTypes "$shared/OrganizationGuide.cs"
    Get-ContractTypes "$engine/CheckerClient.cs" @('AnalysisRequest','AnalysisResult','Suggestion','ToneFinding',
        'ImpactNote','GuideFinding','BrandToneFinding')
    Get-ContractTypes "$engine/DraftReview.cs"
    Get-ContractTypes "$engine/DocumentReview.cs"
    Get-ContractTypes "$engine/ParagraphCheckQueue.cs"
    [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'OfflineCheckerChecks.cs'))
)
Add-Type -TypeDefinition ($code -join [Environment]::NewLine)
$count = [WritingAssistant.Engine.OfflineCheckerChecks]::Run().GetAwaiter().GetResult()
Write-Output "Passed $count managed response and worker assertions."
$fixture = & node "$PSScriptRoot/checker-fixtures.mjs"
if ($LASTEXITCODE) { throw 'Could not prepare the checker fixtures.' }
$cases = [WritingAssistant.Engine.OfflineCheckerChecks]::Replay([Convert]::FromBase64String($fixture))
Write-Output "Matched $cases synthetic JavaScript replies against both Windows editing models."
