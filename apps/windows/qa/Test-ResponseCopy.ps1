# Called only by opt-in offline UI tests. Never write snapshots to disk.
param([string]$ButtonId, [string]$StatusId, [string]$Expected, [string]$Failure, [string]$Success = 'Response copied.',
    [switch]$Floating, [switch]$Panel)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ClipboardProbe.ps1')
function Invoke-CopyCheck([string]$message) {
    if (!$Floating -and !$Panel) {
        Invoke-ReviewControl $ButtonId
        Find-ReviewControl $StatusId $message | Out-Null
        return
    }
    if ($Panel) { Invoke-PanelButton $ButtonId }
    else { Invoke-TestButton (Wait-InlineResult $ButtonId { Find-OwnedElement $assistant $ButtonId }) }
    if ($message) {
        Wait-InlineResult $message { Find-OwnedElement $assistant $message -TextBlock } | Out-Null
    } else {
        Wait-InlineResult 'closed suggestion after Copy' { !(Find-OwnedElement $assistant $ButtonId) } | Out-Null
    }
}
$owner = New-Object System.Windows.Forms.Control
try {
    $saved = [ResponseClipboard]::new($owner.Handle)
    $saved.Lock()
    try {
        Invoke-CopyCheck $Failure
    } finally { [ResponseClipboard]::CloseClipboard() | Out-Null }
    $saved.CheckUnchanged()
    try {
        Invoke-CopyCheck $Success
    } finally {
        $count = $saved.VerifyAndRestore($Expected)
    }
    Write-Output "Passed $ButtonId lock failure and exact retry. Restored $count clipboard formats."
} finally { $owner.Dispose() }
