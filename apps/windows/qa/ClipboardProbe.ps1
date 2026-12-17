# In-memory text snapshots for opt-in desktop QA only.
Add-Type -AssemblyName System.Windows.Forms
if (-not ('ResponseClipboard' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'ResponseClipboard.cs')
}
