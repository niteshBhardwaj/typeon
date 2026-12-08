$ErrorActionPreference = 'Stop'

$word = $null
$draft = $null
$ownInstance = $false
try {
    $word = New-Object -ComObject Word.Application
    if ($word.Documents.Count -ne 0) { throw 'Word returned a session with existing documents. The probe did not open or read them.' }
    $ownInstance = $true
    $draft = $word.Documents.Add()
    $metadata = $draft.SensitivityLabel
    $observation = [ordered]@{
        wordVersion = "$($word.Version)"
        wordBuild = "$($word.Build)"
        fixture = 'New unsaved blank document'
        labelProperty = $null -ne $metadata
        result = 'unavailable'
    }
    if ($null -ne $metadata) {
        try {
            $label = $metadata.GetLabel()
            $observation.result = if ($null -ne $label -and $label.LabelId) { 'label returned' } else { 'no label returned' }
        } catch {
            $failure = $_.Exception.GetBaseException()
            $observation.result = 'GetLabel unavailable'
            $observation.hresult = '0x{0:X8}' -f $failure.HResult
        }
    }
    $observation | ConvertTo-Json
} finally {
    if ($null -ne $draft) { $draft.Close(0) }
    if ($ownInstance) { $word.Quit(0) }
}
