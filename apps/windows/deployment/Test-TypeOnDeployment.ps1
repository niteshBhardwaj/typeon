[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string[]] $DeploymentShell = @((Join-Path $PSHOME 'pwsh.exe'), (Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'))
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Core') { throw 'Run the test driver in PowerShell 7.' }
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputPath) { throw 'Use a new deployment test output directory.' }
$null = New-Item -ItemType Directory -Path $outputPath
$deploy = Join-Path $PSScriptRoot 'Deploy-TypeOn.ps1'
$sign = Join-Path $PSScriptRoot 'New-TypeOnReleaseManifest.ps1'
. (Join-Path $PSScriptRoot 'ReleaseManifest.ps1')

function New-TestCertificate([Security.Cryptography.RSA] $Key) {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=TypeOn Release QA', $Key,
        [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $usages = [Security.Cryptography.OidCollection]::new()
    $null = $usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $true))
    $now = [DateTimeOffset]::UtcNow
    $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddDays(1))
}

function New-Fixture([string] $Name, [string] $Version) {
    $root = (New-Item -ItemType Directory -Path (Join-Path $outputPath $Name)).FullName
    foreach ($fileName in $typeOnRequiredFiles) {
        $path = Join-Path $root $fileName
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        $content = "Fixture $Name $Version $fileName"
        if ($fileName.EndsWith('.xbf')) { $content = 'XBF' + $content }
        if ($fileName -eq 'WritingAssistant.runtimeconfig.json') {
            $content = '{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App"},{"name":"Microsoft.WindowsDesktop.App"}]}}'
        }
        [IO.File]::WriteAllText($path, $content)
    }
    $resources = (New-Item -ItemType Directory -Path (Join-Path $root 'resources')).FullName
    [IO.File]::WriteAllText((Join-Path $resources 'labels.txt'), "Fixture labels $Version")
    $root
}

function Copy-Fixture([string] $Path, [string] $Name) {
    $destination = Join-Path $outputPath $Name
    Copy-Item -LiteralPath $Path -Destination $destination -Recurse
    $destination
}

function Get-TreeSnapshot([string] $Path) {
    @(Get-ChildItem -LiteralPath $Path -File -Force -Recurse | Sort-Object FullName | ForEach-Object {
        '{0} {1}' -f $_.FullName.Substring($Path.Length + 1), (Get-FileHash -LiteralPath $_.FullName).Hash
    }) -join "`n"
}

function Invoke-Check([string] $Name, [string] $Action, [string] $Version, [string] $Payload,
    [string] $ExpectedError, [switch] $WithoutPin) {
    $arguments = @('-NoProfile', '-NonInteractive', '-File', $deploy, '-Action', $Action, '-Scope', 'User',
        '-UserProgramsDirectory', $programs)
    if ($Version) { $arguments += @('-Version', $Version) }
    if ($Payload) { $arguments += @('-Payload', $Payload) }
    if ($Action -eq 'Install' -and -not $WithoutPin) { $arguments += @('-PublisherCertificateSha256', $publisher) }
    $PSNativeCommandUseErrorActionPreference = $false
    $result = (& $shell @arguments 2>&1 | Out-String).Trim()
    $code = $LASTEXITCODE
    $installPreserved = if ($ExpectedError) { (Get-TreeSnapshot $install) -ceq $baseline } else { $null }
    $settingsPreserved = (Get-TreeSnapshot $settings) -ceq $settingsBaseline
    $stageClean = -not (Get-ChildItem -LiteralPath $programs -Directory | Where-Object Name -Match '^TypeOn\.' | Select-Object -First 1)
    $steps.Add([ordered]@{ Name=$Name; Exit=$code; ExpectedError=$ExpectedError; InstallPreserved=$installPreserved;
            SettingsPreserved=$settingsPreserved; StageClean=$stageClean; Output=$result })
    if ($ExpectedError) {
        if ($code -eq 0 -or $result -notmatch $ExpectedError -or -not $installPreserved) { throw "Failed rejection: $Name. $result" }
    } elseif ($code -ne 0) {
        throw "Failed positive control: $Name. $result"
    }
    if (-not ($settingsPreserved -and $stageClean)) { throw "Settings or staging were left in an unexpected state: $Name" }
}

$approvedKey = [Security.Cryptography.RSA]::Create(2048)
$foreignKey = [Security.Cryptography.RSA]::Create(2048)
try {
    $approvedSigner = New-TestCertificate $approvedKey
    $foreignSigner = New-TestCertificate $foreignKey
    $prior = New-Fixture 'prior' '1.0.0'
    $update = New-Fixture 'update' '1.1.0'
    $next = New-Fixture 'next' '1.2.0'
    $firstManifest = & $sign -Payload $prior -Version 1.0.0 -SigningCertificate $approvedSigner
    $publisher = $firstManifest.PublisherCertificateSha256
    $null = & $sign -Payload $update -Version 1.1.0 -SigningCertificate $approvedSigner
    $null = & $sign -Payload $next -Version 1.2.0 -SigningCertificate $approvedSigner
    $unsigned = New-Fixture 'unsigned' '1.2.0'
    $wrongPublisher = New-Fixture 'wrong-publisher' '1.2.0'
    $foreignManifest = & $sign -Payload $wrongPublisher -Version 1.2.0 -SigningCertificate $foreignSigner
    if ($foreignManifest.PublisherCertificateSha256 -eq $publisher -or $foreignSigner.Subject -ne $approvedSigner.Subject) {
        throw 'Expected two certificates with the same subject and different fingerprints.'
    }

    $altered = Copy-Fixture $next 'altered-file'
    [IO.File]::AppendAllText((Join-Path $altered 'writing_engine.dll'), 'Altered fixture')
    $added = Copy-Fixture $next 'added-file'
    [IO.File]::WriteAllText((Join-Path $added 'resources/extra.txt'), 'Unsigned fixture')
    $missing = Copy-Fixture $next 'missing-file'
    Remove-Item -LiteralPath (Join-Path $missing 'resources/labels.txt')
    $incomplete = Copy-Fixture $next 'missing-runtime'
    Remove-Item -LiteralPath (Join-Path $incomplete 'hostfxr.dll')
    $missingTheme = Copy-Fixture $next 'missing-theme'
    Remove-Item -LiteralPath (Join-Path $missingTheme 'Microsoft.UI.Xaml/Themes/generic.xbf')
    $brokenTheme = Copy-Fixture $next 'broken-theme'
    [IO.File]::WriteAllText((Join-Path $brokenTheme 'Microsoft.UI.Xaml/Themes/themeresources.xbf'), 'invalid')
    $emptyClient = Copy-Fixture $next 'empty-client'
    [IO.File]::WriteAllText((Join-Path $emptyClient 'nvdaControllerClient.dll'), '')
    $dependent = Copy-Fixture $next 'framework-dependent'
    [IO.File]::WriteAllText((Join-Path $dependent 'WritingAssistant.runtimeconfig.json'),
        '{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App"}]}}')
    $unsignedIncomplete = New-Fixture 'incomplete-before-signing' '1.2.0'
    Remove-Item -LiteralPath (Join-Path $unsignedIncomplete 'Microsoft.UI.Xaml/Themes/themeresources.xbf')
    try {
        $null = & $sign -Payload $unsignedIncomplete -Version 1.2.0 -SigningCertificate $approvedSigner
        throw 'An incomplete publish was signed.'
    } catch {
        if ($_.Exception.Message -notmatch 'Missing Microsoft.UI.Xaml/Themes/themeresources.xbf') { throw }
    }
    if (Test-Path -LiteralPath (Join-Path $unsignedIncomplete $releaseManifestName)) { throw 'Invalid payload received a manifest.' }
    $alteredManifest = Copy-Fixture $next 'altered-manifest'
    $manifestPath = Join-Path $alteredManifest 'TypeOn.release.p7m'
    $bytes = [IO.File]::ReadAllBytes($manifestPath)
    $formatPosition = [Text.Encoding]::Latin1.GetString($bytes).IndexOf('TypeOn.Windows.Release.v1', [StringComparison]::Ordinal)
    if ($formatPosition -lt 0) { throw 'Could not find the signed manifest content in the test package.' }
    $bytes[$formatPosition] = [byte][char]'X'
    [IO.File]::WriteAllBytes($manifestPath, $bytes)

    foreach ($shell in $DeploymentShell) {
        $runtime = & $shell -NoProfile -NonInteractive -Command '$PSVersionTable.PSVersion.ToString()'
        if ($LASTEXITCODE -ne 0) { throw "Could not check the deployment shell version for $shell." }
        $suite = (New-Item -ItemType Directory -Path (Join-Path $outputPath "powershell-$runtime")).FullName
        $programs = (New-Item -ItemType Directory -Path (Join-Path $suite 'Programs')).FullName
        $settings = (New-Item -ItemType Directory -Path (Join-Path $suite 'profile')).FullName
        $install = Join-Path $programs 'TypeOn'
        [IO.File]::WriteAllText((Join-Path $settings 'app-exclusions.json'), '["update-fixture.exe"]')
        [IO.File]::WriteAllText((Join-Path $settings 'preferences.json'), '{"dialect":"en-GB","dictionary":["RelayBoard"]}')
        $settingsBaseline = Get-TreeSnapshot $settings
        $steps = [Collections.Generic.List[object]]::new()
        try {
            Invoke-Check 'Install approved v1.0.0' Install '1.0.0' $prior
            Invoke-Check 'Upgrade to approved v1.1.0' Install '1.1.0' $update
            $baseline = Get-TreeSnapshot $install
            if ($baseline -notmatch '(?m)^\.typeon-install-version ' -or
                (Get-Content -LiteralPath (Join-Path $install '.typeon-install-version') -Raw) -ne '1.1.0' -or
                (Get-FileHash -LiteralPath (Join-Path $update 'writing_engine.dll')).Hash -ne
                (Get-FileHash -LiteralPath (Join-Path $install 'writing_engine.dll')).Hash) {
                throw 'The approved update did not promote the expected version and engine.'
            }
            Invoke-Check 'Require an out-of-band publisher pin' Install '1.2.0' $next 'approved publisher certificate' -WithoutPin
            Invoke-Check 'Reject unsigned package' Install '1.2.0' $unsigned 'signed TypeOn release manifest is required'
            Invoke-Check 'Reject valid signature from wrong publisher with same subject' Install '1.2.0' $wrongPublisher 'unexpected publisher certificate'
            Invoke-Check 'Reject altered signed manifest' Install '1.2.0' $alteredManifest 'Invalid TypeOn release manifest signature'
            Invoke-Check 'Reject altered engine bytes' Install '1.2.0' $altered 'file hash mismatch: writing_engine.dll'
            Invoke-Check 'Reject file omitted from signed inventory' Install '1.2.0' $added 'Unsigned file in the TypeOn release: resources/extra.txt'
            Invoke-Check 'Reject missing signed file' Install '1.2.0' $missing 'Files are missing from the TypeOn release: resources/labels.txt'
            Invoke-Check 'Reject incomplete runtime' Install '1.2.0' $incomplete 'Missing hostfxr.dll'
            Invoke-Check 'Reject missing WinUI theme' Install '1.2.0' $missingTheme 'Missing Microsoft.UI.Xaml/Themes/generic.xbf'
            Invoke-Check 'Reject damaged WinUI theme' Install '1.2.0' $brokenTheme 'Invalid compiled TypeOn resource'
            Invoke-Check 'Reject empty accessibility client' Install '1.2.0' $emptyClient 'Empty TypeOn release file'
            Invoke-Check 'Reject framework-dependent publish' Install '1.2.0' $dependent 'requires a self-contained'
            Invoke-Check 'Reject correctly signed downgrade' Install '1.0.0' $prior 'newer than 1.0.0'
            Invoke-Check 'Reject relabeled signed downgrade' Install '1.2.0' $prior 'does not describe requested version 1.2.0'

            $heldFile = [IO.File]::Open((Join-Path $next 'resources/labels.txt'), 'Open', 'Read', 'None')
            try {
                Invoke-Check 'Preserve installation on copy failure' Install '1.2.0' $next 'being\s+used\s+by\s+another\s+process|sharing\s+violation'
            } finally {
                $heldFile.Dispose()
            }
            $heldFile = [IO.File]::Open((Join-Path $install 'WritingAssistant.dll'), 'Open', 'Read', 'Read')
            try {
                Invoke-Check 'Preserve installation when Windows blocks moving it' Install '1.2.0' $next 'Access\s+to\s+the\s+path|sharing\s+violation'
            } finally {
                $heldFile.Dispose()
            }
            Invoke-Check 'Retry same approved package after failure' Install '1.2.0' $next
            Invoke-Check 'Detect v1.2.0 after retry' Detect '1.2.0'
            $theme = Join-Path $install 'Microsoft.UI.Xaml/Themes/generic.xbf'
            Remove-Item -LiteralPath $theme
            $baseline = Get-TreeSnapshot $install
            Invoke-Check 'Detect missing compiled theme' Detect '1.2.0' $null '^$'
            Invoke-Check 'Repair same version' Install '1.2.0' $next
            Invoke-Check 'Detect restored theme' Detect '1.2.0'
            Invoke-Check 'Uninstall application and keep settings' Uninstall
            if (Test-Path -LiteralPath $install) { throw 'Uninstall left the test application in place.' }
        } finally {
            [ordered]@{ Runtime=$runtime; ApprovedCertificateSha256=$publisher;
                ForeignCertificateSha256=$foreignManifest.PublisherCertificateSha256;
                CertificateSubject=$approvedSigner.Subject; SettingsBaseline=$settingsBaseline; Steps=$steps } |
                ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $suite 'verification.json') -Encoding UTF8
        }
        Write-Output "PowerShell $runtime passed $($steps.Count) deployment checks."
    }
} finally {
    if ($approvedSigner) { $approvedSigner.Dispose() }
    if ($foreignSigner) { $foreignSigner.Dispose() }
    $approvedKey.Dispose()
    $foreignKey.Dispose()
}
