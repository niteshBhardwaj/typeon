# Create a new, synthetic read-only copy of Microsoft's blank TypeOn sideload document.
# The source is opened read-only. No Office settings or certificates are changed.
param(
    [Parameter(Mandatory)][string]$Template,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$source = (Resolve-Path -LiteralPath $Template).ProviderPath
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($source) -ne '.docx' -or [IO.Path]::GetExtension($target) -ne '.docx') {
    throw 'Use .docx paths for the template and the new file.'
}

function Read-FixtureXml($archive, [string]$name) {
    $part = $archive.GetEntry($name)
    if (!$part -or $part.Length -gt 1MB) { throw "Unexpected template part $name." }
    $xml = [Xml.XmlDocument]::new()
    $xml.XmlResolver = $null
    $stream = $part.Open()
    try { $xml.Load($stream) } finally { $stream.Dispose() }
    return $xml
}

$zip = [IO.Compression.ZipFile]::OpenRead($source)
try {
    $extension = Read-FixtureXml $zip 'word/webextensions/webextension.xml'
    $reference = $extension.DocumentElement.reference
    if ($reference.id -ne '32150785-6b40-45ab-b242-46b5ce87745d' -or $reference.store -ne 'developer') {
        throw 'Expected the TypeOn development add-in.'
    }
    $document = Read-FixtureXml $zip 'word/document.xml'
    $settings = Read-FixtureXml $zip 'word/settings.xml'
    $ns = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
    $paragraphs = $document.GetElementsByTagName('p', $ns)
    if ($paragraphs.Count -ne 1 -or $document.GetElementsByTagName('t', $ns).Count -or
        $settings.GetElementsByTagName('documentProtection', $ns).Count) {
        throw 'Expected a blank single-paragraph sideload template without protection.'
    }
    $run = $document.CreateElement('w', 'r', $ns)
    $text = $document.CreateElement('w', 't', $ns)
    $text.InnerText = 'We was ready. Use teh box in order to go.'
    [void]$run.AppendChild($text)
    [void]$paragraphs[0].AppendChild($run)
    $protection = $settings.CreateElement('w', 'documentProtection', $ns)
    [void]$protection.SetAttribute('edit', $ns, 'readOnly')
    [void]$protection.SetAttribute('enforcement', $ns, '1')
    [void]$settings.DocumentElement.InsertBefore($protection, $settings.DocumentElement.compat)

    $output = [IO.Compression.ZipFile]::Open($target, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $zip.Entries) {
            $stream = $output.CreateEntry($entry.FullName).Open()
            try {
                switch ($entry.FullName) {
                    'word/document.xml' { $document.Save($stream) }
                    'word/settings.xml' { $settings.Save($stream) }
                    default {
                        $inputStream = $entry.Open()
                        try { $inputStream.CopyTo($stream) } finally { $inputStream.Dispose() }
                    }
                }
            } finally { $stream.Dispose() }
        }
    } finally { $output.Dispose() }
} finally { $zip.Dispose() }
Write-Output $target
