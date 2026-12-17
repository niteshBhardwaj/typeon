$releaseManifestName = 'TypeOn.release.p7m'
$releaseManifestFormat = 'TypeOn.Windows.Release.v1'
$releaseDigest = '2.16.840.1.101.3.4.2.1' # SHA-256
$codeSigningUsage = '1.3.6.1.5.5.7.3.3'
$installVersionMarker = '.typeon-install-version'

# Keep the unpackaged WinUI assets and the runtime together at every release step.
$typeOnRequiredFiles = @(
    'WritingAssistant.exe', 'WritingAssistant.dll', 'WritingAssistant.pri', 'App.xbf', 'MainWindow.xbf',
    'writing_engine.dll', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'Microsoft.UI.Xaml.dll',
    'System.Private.CoreLib.dll', 'System.Windows.Forms.dll', 'Microsoft.WindowsAppRuntime.dll',
    'CoreMessagingXP.dll', 'Microsoft.Internal.FrameworkUdk.dll', 'Microsoft.UI.Windowing.Core.dll',
    'Microsoft.UI.Xaml.Internal.dll', 'Microsoft.UI.Xaml.Controls.dll',
    'Microsoft.WinUI.dll', 'Interop.UIAutomationClient.dll', 'CommunityToolkit.Mvvm.dll',
    'CommunityToolkit.WinUI.Controls.SettingsControls.dll',
    'WritingAssistant.runtimeconfig.json', 'WritingAssistant.deps.json', 'WinRT.Runtime.dll',
    'WritingAssistant.Engine.dll', 'WritingAssistant.Badge.dll', 'WritingAssistant.Focus.dll', 'TypeOn.Preferences.dll',
    'Microsoft.UI.Xaml/Themes/generic.xbf', 'Microsoft.UI.Xaml/Themes/themeresources.xbf',
    'nvdaControllerClient.dll', 'nvda-controller-license.txt', 'nvda-controller-source.md',
    'scowl-license.txt', 'fluent-emoji-license.txt'
)

function Assert-TypeOnPayload([string] $Root) {
    foreach ($name in $typeOnRequiredFiles) {
        $file = Get-Item -LiteralPath (Join-Path $Root $name) -Force -ErrorAction SilentlyContinue
        if (-not $file -or $file.PSIsContainer) { throw "Publish the complete self-contained TypeOn release. Missing $name." }
        if (-not $file.Length) { throw "Empty TypeOn release file: $name." }
        if ($name.EndsWith('.xbf')) {
            $stream = $file.OpenRead()
            try {
                $header = [byte[]]::new(3)
                if ($stream.Read($header, 0, 3) -ne 3 -or [Text.Encoding]::ASCII.GetString($header) -cne 'XBF' -or $stream.Length -lt 4) {
                    throw "Invalid compiled TypeOn resource: $name."
                }
            } finally { $stream.Dispose() }
        }
    }
    $config = Get-Content -LiteralPath (Join-Path $Root 'WritingAssistant.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($config.runtimeOptions.framework -or $config.runtimeOptions.frameworks -or
        'Microsoft.NETCore.App' -notin $config.runtimeOptions.includedFrameworks.name -or
        'Microsoft.WindowsDesktop.App' -notin $config.runtimeOptions.includedFrameworks.name) {
        throw 'TypeOn requires a self-contained Windows desktop publish.'
    }
}

function Import-TypeOnCms {
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        Add-Type -AssemblyName System.Security
    } else {
        Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    }
}

function Assert-NoLinks([string] $Path) {
    for ($item = Get-Item -LiteralPath $Path -Force; $item; $item = $item.Parent) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Deployment does not follow reparse points: $($item.FullName)"
        }
    }
    if (Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1) {
        throw "Deployment does not accept a tree with reparse points: $Path"
    }
}

function Get-TypeOnCertificateSha256([Security.Cryptography.X509Certificates.X509Certificate2] $Certificate) {
    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        [BitConverter]::ToString($sha256.ComputeHash($Certificate.RawData)).Replace('-', '')
    } finally {
        $sha256.Dispose()
    }
}

function Assert-TypeOnSigningCertificate([Security.Cryptography.X509Certificates.X509Certificate2] $Certificate) {
    $now = [DateTime]::UtcNow
    if ($now -lt $Certificate.NotBefore.ToUniversalTime() -or $now -gt $Certificate.NotAfter.ToUniversalTime()) {
        throw 'The TypeOn release signing certificate is outside its validity period.'
    }
    $eku = $Certificate.Extensions['2.5.29.37']
    if (-not $eku -or $codeSigningUsage -notin $eku.EnhancedKeyUsages.Value) {
        throw 'The TypeOn release signing certificate must allow code signing.'
    }
    $keyUsage = $Certificate.Extensions['2.5.29.15']
    if ($keyUsage -and -not ($keyUsage.KeyUsages -band [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature)) {
        throw 'The TypeOn release signing certificate must allow digital signatures.'
    }
}

function Get-TypeOnPayloadFiles([string] $Root) {
    $prefix = $Root.TrimEnd('\') + '\'
    foreach ($file in Get-ChildItem -LiteralPath $Root -File -Recurse -Force) {
        $relative = $file.FullName.Substring($prefix.Length).Replace('\', '/')
        if ($relative -ne $releaseManifestName) {
            [pscustomobject]@{ Path = $relative; FullName = $file.FullName }
        }
    }
}

function Assert-TypeOnRelease([string] $Root, [version] $Version, [string] $PublisherCertificateSha256, [switch] $InstalledTree) {
    Assert-NoLinks $Root
    Assert-TypeOnPayload $Root
    $manifestFile = Get-Item -LiteralPath (Join-Path $Root $releaseManifestName) -ErrorAction SilentlyContinue
    if (-not $manifestFile -or $manifestFile.PSIsContainer -or $manifestFile.Length -gt 4MB) {
        throw 'A signed TypeOn release manifest is required (maximum 4 MiB).'
    }

    Import-TypeOnCms
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    try {
        $cms.Decode([IO.File]::ReadAllBytes($manifestFile.FullName))
    } catch {
        throw 'Invalid TypeOn release manifest signature data.'
    }
    if ($cms.SignerInfos.Count -ne 1 -or $cms.Certificates.Count -ne 1 -or $cms.Detached -or
        $cms.SignerInfos[0].DigestAlgorithm.Value -ne $releaseDigest) {
        throw 'The TypeOn release manifest requires a single signer certificate and SHA-256 signature over embedded content.'
    }
    $certificate = $cms.SignerInfos[0].Certificate
    if (-not $certificate -or (Get-TypeOnCertificateSha256 $certificate) -ne $PublisherCertificateSha256) {
        throw 'The TypeOn release manifest was signed by an unexpected publisher certificate.'
    }
    Assert-TypeOnSigningCertificate $certificate
    try {
        # The deployment configuration pins the exact certificate independently of the payload.
        $cms.CheckSignature($true)
    } catch {
        throw 'Invalid TypeOn release manifest signature.'
    }

    $manifest = [Text.UTF8Encoding]::new($false, $true).GetString($cms.ContentInfo.Content) | ConvertFrom-Json
    if ($manifest.format -cne $releaseManifestFormat -or $manifest.version -cne $Version.ToString() -or
        $manifest.files -isnot [array] -or $manifest.files.Count -eq 0) {
        throw "The signed TypeOn release manifest does not describe requested version $Version."
    }

    $hashes = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.files) {
        if ($entry.path -isnot [string] -or [string]::IsNullOrWhiteSpace($entry.path) -or
            $entry.sha256 -isnot [string] -or $entry.sha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or
            $hashes.ContainsKey($entry.path)) {
            throw 'The signed TypeOn release manifest has an invalid or duplicate file entry.'
        }
        $hashes.Add($entry.path, $entry.sha256)
    }
    foreach ($file in Get-TypeOnPayloadFiles $Root) {
        # Only the installed copy has a local marker. The signed version
        # above must match the version read from that marker.
        if ($InstalledTree -and $file.Path -eq $installVersionMarker) { continue }
        if (-not $hashes.ContainsKey($file.Path)) {
            throw "Unsigned file in the TypeOn release: $($file.Path)"
        }
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $hashes[$file.Path]) {
            throw "TypeOn release file hash mismatch: $($file.Path)"
        }
        $null = $hashes.Remove($file.Path)
    }
    if ($hashes.Count) {
        throw "Files are missing from the TypeOn release: $($hashes.Keys -join ', ')"
    }
}
