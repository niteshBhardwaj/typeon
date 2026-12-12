# Unpackaged WinUI can fall back to loose theme dictionaries when the
# per-user resource manager is unavailable. Use the exact SDK version in the app PRI.
param(
    [Parameter(Mandatory)][string]$MakePri,
    [Parameter(Mandatory)][string]$IndexPath,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$dump = Join-Path ([IO.Path]::GetTempPath()) ("typeon-" + [guid]::NewGuid().ToString('N') + ".xml")
try {
    & $MakePri dump /if $IndexPath /of $dump /dt detailed /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not read the Windows resource index." }
    $index = [xml]::new()
    $index.XmlResolver = $null
    $index.Load($dump)
    [IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
    foreach ($file in 'generic.xbf', 'themeresources.xbf') {
        $uri = "/Files/Microsoft.UI.Xaml/Themes/$file"
        $value = $index.SelectSingleNode("//NamedResource[contains(@uri,'$uri')]/Candidate[@type='EmbeddedData']/Base64Value")
        if (!$value) { throw "Missing $file in Windows resource index." }
        $bytes = [Convert]::FromBase64String($value.InnerText)
        if ($bytes.Length -lt 4 -or [Text.Encoding]::ASCII.GetString($bytes, 0, 3) -ne 'XBF') {
            throw "Invalid compiled theme $file."
        }
        [IO.File]::WriteAllBytes((Join-Path $OutputDirectory $file), $bytes)
    }
} finally {
    if (Test-Path -LiteralPath $dump) { Remove-Item -LiteralPath $dump }
}
