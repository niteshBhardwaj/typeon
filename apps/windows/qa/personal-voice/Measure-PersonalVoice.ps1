[CmdletBinding(DefaultParameterSetName = 'Local')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Local')][string] $Runtime,
    [Parameter(Mandatory, ParameterSetName = 'Local')][string] $Model,
    [Parameter(Mandatory, ParameterSetName = 'Groq')][switch] $Groq,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $Fixture = 'fixtures/personal-voice/task-31-local.json'
)

$ErrorActionPreference = 'Stop'
$adapterScript = Join-Path $PSScriptRoot 'rewrite-adapter.mjs'
$adapterEnvironment = @{}
$inheritedKey = $env:GROQ_API_KEY
if ($Groq) {
    $key = $inheritedKey
    if ([string]::IsNullOrWhiteSpace($key)) {
        $vault = 'docs/desktop-build-plan/.workflow/TASK-31/groq-key.dpapi'
        if (!(Test-Path -LiteralPath $vault -PathType Leaf)) {
            throw 'Set GROQ_API_KEY or save a local Windows-encrypted test key before running the Groq evaluator.'
        }
        $secret = ConvertTo-SecureString (Get-Content -LiteralPath $vault -Raw).Trim()
        try { $key = [System.Net.NetworkCredential]::new('', $secret).Password }
        finally { $secret.Dispose() }
    }
    if ([string]::IsNullOrWhiteSpace($key)) { throw 'The Groq key is empty.' }
    $adapterEnvironment.GROQ_API_KEY = $key.Trim()
    $key = $null
} else {
    $runtimeExe = (Resolve-Path -LiteralPath $Runtime).Path
    $modelFile = (Resolve-Path -LiteralPath $Model).Path
}
$fixtureFile = (Resolve-Path -LiteralPath $Fixture).Path
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $out 'service')).FullName
$serviceExe = (Resolve-Path 'services/preferences-sync/bin/Release/net10.0/TypeOn.Preferences.Sync.exe').Path
$evaluator = (Resolve-Path (Join-Path $PSScriptRoot 'bin/x64/Release/net10.0-windows10.0.19041.0/PersonalVoiceEvaluation.dll')).Path
$processes = @()

function New-LoopbackPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Wait-ForHttp($process, $uri, $status) {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "The local helper exited with $($process.ExitCode)." }
        try {
            $reply = Invoke-WebRequest -Uri $uri -NoProxy -SkipHttpErrorCheck -ConnectionTimeoutSeconds 2
            if ($reply.StatusCode -eq $status) { return }
        } catch {
            # A loopback connection or response can time out while the model loads.
        }
        Start-Sleep -Milliseconds 300
    }
    throw "The local helper did not become ready at $uri."
}

try {
    if ($Groq) {
        $env:GROQ_API_KEY = $null
        $provider = 'groq'
        $modelName = 'qwen/qwen3.8-27b'
        $adapterArguments = '"{0}" groq "{1}"' -f $adapterScript, $out
    } else {
        $provider = 'llama'
        $modelName = Split-Path $modelFile -Leaf
        $modelPort = New-LoopbackPort
        $modelOrigin = "http://127.0.0.1:$modelPort"
        $argsForModel = '-m "{0}" --host 127.0.0.1 --port {1} --alias qwen3-4b --n-gpu-layers 0 --threads 8 --ctx-size 2048 --parallel 1 --no-webui' -f $modelFile, $modelPort
        $modelProcess = Start-Process -FilePath $runtimeExe -ArgumentList $argsForModel -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $out 'model.log') -RedirectStandardError (Join-Path $out 'model-errors.log')
        $processes += $modelProcess
        Wait-ForHttp $modelProcess "$modelOrigin/health" 200
        $adapterArguments = '"{0}" llama "{1}" "{2}"' -f $adapterScript, $out, $modelOrigin
    }

    $adapter = Start-Process node -ArgumentList $adapterArguments -Environment $adapterEnvironment `
        -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $out 'adapter-errors.log')
    $processes += $adapter
    $adapterEnvironment.Clear()
    $originFile = Join-Path $out 'adapter-origin.txt'
    for ($i = 0; $i -lt 60 -and !(Test-Path -LiteralPath $originFile); $i++) {
        if ($adapter.HasExited) { throw 'The model adapter exited.' }
        Start-Sleep -Milliseconds 100
    }
    $providerOrigin = (Get-Content -LiteralPath $originFile -Raw).Trim()
    if ($providerOrigin -notmatch '^http://127\.0\.0\.1:\d+$') { throw 'The model adapter is not using loopback.' }

    $keys = @{}
    foreach ($account in 'qa31-local-writer','qa31-local-basic') {
        $keys[$account] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes($account.PadRight(43,'q'))))
    }
    $serviceOrigin = "http://127.0.0.1:$(New-LoopbackPort)"
    @{
        Urls = $serviceOrigin; DataDirectory = (Join-Path $work 'data'); AccountKeys = $keys
        Logging = @{ LogLevel = @{ Default = 'Warning' } }
        Inference = @{
            ProviderUrl = "$providerOrigin/model"; Concurrent = 1; PerMinute = 90; TimeoutMs = 25000
            Accounts = @{ 'qa31-local-writer' = 'generation'; 'qa31-local-basic' = 'generation' }
            PersonalVoice = @{ 'qa31-local-writer' = $true }
        }
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $work 'appsettings.json')
    $gateway = Start-Process -FilePath $serviceExe -WorkingDirectory $work -PassThru -WindowStyle Hidden `
        -RedirectStandardError (Join-Path $out 'gateway-errors.log') -RedirectStandardOutput (Join-Path $out 'gateway.log')
    $processes += $gateway
    Wait-ForHttp $gateway $serviceOrigin 404
    dotnet $evaluator $serviceOrigin $out $fixtureFile | Tee-Object -FilePath (Join-Path $out 'collector.log')
    if ($LASTEXITCODE) { throw "Personal Voice evaluator exited with code $LASTEXITCODE." }
    $stored = Join-Path $work 'data/personal-voice/qa31-local-writer.json'
    if (Test-Path -LiteralPath $stored) { throw 'The disposable voice profile remained on disk.' }

    $run = [ordered]@{ Timestamp = (Get-Date).ToString('o'); Model = $modelName; Provider = $provider
        GatewaySha256 = (Get-FileHash (Join-Path (Split-Path $serviceExe) 'TypeOn.Preferences.Sync.dll')).Hash
        Fixture = (Split-Path $fixtureFile -Leaf); FixtureSha256 = (Get-FileHash $fixtureFile).Hash
        AdapterSha256 = (Get-FileHash $adapterScript).Hash
        LoopbackOnly = !$Groq; ProfileFileRemoved = $true }
    if ($Groq) {
        $run.VoiceEditsSha256 = (Get-FileHash (Join-Path $PSScriptRoot 'voice-edits.mjs')).Hash
    } else {
        $run.ModelSha256 = (Get-FileHash $modelFile).Hash
        $run.RuntimeSha256 = (Get-FileHash $runtimeExe).Hash
        $run.Threads = 8
        $run.GpuLayers = 0
    }
    $run | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'run.json')
} finally {
    if ($Groq) { $env:GROQ_API_KEY = $inheritedKey }
    for ($i = $processes.Count - 1; $i -ge 0; $i--) {
        $process = $processes[$i]
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
}
