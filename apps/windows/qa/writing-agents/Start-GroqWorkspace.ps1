param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][string] $AccountFixture
)

$ErrorActionPreference = 'Stop'
$fixture = (Resolve-Path -LiteralPath $AccountFixture).Path
$app = (Resolve-Path 'apps/windows/WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe').Path
$hosted = (Resolve-Path 'services/preferences-sync/bin/Release/net10.0/TypeOn.Preferences.Sync.exe').Path
$adapter = (Resolve-Path "$PSScriptRoot/../personal-voice/rewrite-adapter.mjs").Path
$output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$gatewayDir = (New-Item -ItemType Directory -Path (Join-Path $output 'gateway')).FullName
$profile = Join-Path $output 'profile'
$secret = $env:GROQ_API_KEY
if (!$secret) {
    $encrypted = (Get-Content -LiteralPath 'docs/desktop-build-plan/.workflow/TASK-31/groq-key.dpapi' -Raw).Trim()
    $protected = ConvertTo-SecureString $encrypted
    try { $secret = [Net.NetworkCredential]::new('', $protected).Password }
    finally { $protected.Dispose() }
}
if ([string]::IsNullOrWhiteSpace($secret)) { throw 'Configure the Groq API key for this test.' }
$accountId = 'task27-task46-' + [guid]::NewGuid().ToString('N')
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_')
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
$modelProcess = $gatewayProcess = $appProcess = $null
$installed = $false
try {
    $adapterArgs = @{
        FilePath = 'node'; ArgumentList = ('"{0}" groq "{1}"' -f $adapter,$output)
        Environment = @{ GROQ_API_KEY = $secret.Trim() }; WindowStyle = 'Hidden'; PassThru = $true
        RedirectStandardError = (Join-Path $output 'adapter-errors.log')
    }
    $modelProcess = Start-Process @adapterArgs
    $adapterArgs.Environment.Clear()
    $secret = $null
    $originFile = Join-Path $output 'adapter-origin.txt'
    for ($attempt = 0; $attempt -lt 80 -and !(Test-Path -LiteralPath $originFile); $attempt++) {
        if ($modelProcess.HasExited) { throw 'The Groq adapter exited.' }
        Start-Sleep -Milliseconds 125
    }
    $providerOrigin = (Get-Content -LiteralPath $originFile -Raw).Trim()
    if ($providerOrigin -notmatch '^http://127\.0\.0\.1:\d+$') { throw 'The adapter did not bind to loopback.' }
    @{
        Urls = 'http://127.0.0.1:0'
        DataDirectory = (Join-Path $gatewayDir 'data')
        AccountKeys = @{ $accountId = $hash }
        Inference = @{
            ProviderUrl = "$providerOrigin/model"; Concurrent = 1; PerMinute = 30; TimeoutMs = 9000
            Accounts = @{ $accountId = 'generation' }
            PersonalVoice = @{ $accountId = $true }
        }
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $gatewayDir 'appsettings.json')
    $gatewayLog = Join-Path $output 'gateway.log'
    $gatewayArgs = @{
        FilePath = $hosted; WorkingDirectory = $gatewayDir; PassThru = $true; WindowStyle = 'Hidden'
        Environment = @{ GROQ_API_KEY = $null }; RedirectStandardOutput = $gatewayLog
        RedirectStandardError = (Join-Path $output 'gateway-errors.log')
    }
    $gatewayProcess = Start-Process @gatewayArgs
    $endpoint = $null
    for ($attempt = 0; $attempt -lt 80 -and !$endpoint; $attempt++) {
        if ($gatewayProcess.HasExited) { throw 'The TypeOn gateway exited.' }
        $ready = Select-String -LiteralPath $gatewayLog -Pattern 'Now listening on: (http://127\.0\.0\.1:\d+)' -ErrorAction SilentlyContinue
        if ($ready) { $endpoint = $ready.Matches[0].Groups[1].Value + '/' }
        else { Start-Sleep -Milliseconds 125 }
    }
    if (!$endpoint) { throw 'The gateway did not bind to loopback.' }
    $oldFixtureKey = $env:TYPEON_QA_ACCESS_KEY
    try {
        $env:TYPEON_QA_ACCESS_KEY = $key
        & $fixture install $endpoint $accountId $profile | Out-Null
        if ($LASTEXITCODE) { throw 'Could not provision the disposable workspace account.' }
    } finally { $env:TYPEON_QA_ACCESS_KEY = $oldFixtureKey }
    $installed = $true
    $resource = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes($endpoint + [char]10 + $accountId)))
    $workspace = (New-Item -ItemType Directory -Path (Join-Path $profile "workspaces/$resource") -Force).FullName
    '{"enabled":true,"attachments":[],"jobs":[]}' | Set-Content -LiteralPath (Join-Path $workspace 'workspace.json')
    $traits = @{
        message = @{ register = 'conversational'; sentenceLength = 'short'; contractions = $true }
        document = @{ register = 'formal'; sentenceLength = 'varied'; contractions = $false }
    } | ConvertTo-Json -Depth 4
    $enroll = @{
        NoProxy = $true; Method = 'Put'; Uri = "$($endpoint)v1/voice/$accountId"
        Headers = @{ Authorization = "Bearer $key" }; ContentType = 'application/json'; Body = $traits
    }
    $voice = Invoke-RestMethod @enroll
    if (!$voice.profile.revision) { throw 'The disposable voice profile did not save.' }
    $arguments = @('--workspace','--checking-off', ('"--preferences-dir={0}"' -f $profile),
        ('"--badge-anchors={0}"' -f (Join-Path $output 'anchors.json')),
        ('"--exclusions-file={0}"' -f (Join-Path $output 'exclusions.json')))
    $appProcess = Start-Process $app -ArgumentList $arguments -PassThru -Environment @{ GROQ_API_KEY = $null }
    $launch = [ordered]@{
        timestamp = (Get-Date).ToString('o')
        app = $appProcess.Id; modelAdapter = $modelProcess.Id; gateway = $gatewayProcess.Id
        account = $accountId; endpoint = $endpoint; profile = $profile
        appSha256 = (Get-FileHash (Join-Path (Split-Path $app) 'WritingAssistant.dll')).Hash
        adapterSha256 = (Get-FileHash $adapter).Hash
        model = 'qwen/qwen3.8-27b'
    }
    $launch | ConvertTo-Json | Tee-Object -FilePath (Join-Path $output 'launch.json')
} catch {
    if ($installed) { & $fixture remove $endpoint $accountId $profile | Out-Null }
    foreach ($process in @($appProcess,$gatewayProcess,$modelProcess)) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
    throw
}
