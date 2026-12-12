# Exercise a live service with two offline replicas and two synthetic accounts.
param([Parameter(Mandatory)][string]$DataDirectory, [string]$DesktopDirectory)

$ErrorActionPreference = 'Stop'
$DataDirectory = [IO.Path]::GetFullPath($DataDirectory)
if (Test-Path $DataDirectory) { throw 'Use a new directory for this test.' }
New-Item -ItemType Directory $DataDirectory | Out-Null
$service = Join-Path $PSScriptRoot 'bin/Release/net10.0/TypeOn.Preferences.Sync.exe'
if (-not (Test-Path $service)) { throw 'Build the Release sync service first.' }

function New-AccessKey {
    [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).
        TrimEnd('=').Replace('+', '-').Replace('/', '_')
}
function Get-KeyHash($key) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
}
function Start-SyncService($port) {
    $info = [Diagnostics.ProcessStartInfo]::new($service)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.ArgumentList.Add('--urls')
    $info.ArgumentList.Add("http://127.0.0.1:$port")
    $info.Environment['AccountKeys__one'] = Get-KeyHash $keyOne
    $info.Environment['AccountKeys__two'] = Get-KeyHash $keyTwo
    $info.Environment['DataDirectory'] = $DataDirectory
    $process = [Diagnostics.Process]::Start($info)
    try {
        for ($lineNumber = 0; $lineNumber -lt 30; $lineNumber++) {
            $line = $process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
            if ($null -eq $line) { throw $process.StandardError.ReadToEnd() }
            if ($line -match 'Now listening on: (http://127\.0\.0\.1:\d+)') {
                return @{ Process = $process; Origin = $Matches[1] }
            }
        }
        throw 'No listen address was reported.'
    } catch {
        if (-not $process.HasExited) { $process.Kill() }
        $process.Dispose()
        throw
    }
}
function Stop-SyncService($server) {
    if ($server -and -not $server.Process.HasExited) {
        $server.Process.Kill()
        $server.Process.WaitForExit()
    }
    if ($server) { $server.Process.Dispose() }
}
function Send-Replica($accountId, $key, $entries, $expectedStatus = 200) {
    $request = @{
        Uri = "$origin/v1/preferences"
        Method = 'Post'
        TimeoutSec = 5
        ContentType = 'application/json'
        Headers = @{ Authorization = "Bearer $key" }
        Body = @{ account = $accountId; state = @{ entries = $entries } } | ConvertTo-Json -Depth 8 -Compress
        SkipHttpErrorCheck = $true
    }
    $response = Invoke-WebRequest @request
    if ([int]$response.StatusCode -ne $expectedStatus) {
        throw "Expected HTTP $expectedStatus for account $accountId, got $($response.StatusCode)."
    }
    if ($expectedStatus -eq 200) {
        $reply = $response.Content | ConvertFrom-Json -AsHashtable
        if ($reply.account -ne $accountId) { throw 'Wrong account returned.' }
        return $reply.state.entries
    }
}
function Assert-Check($condition, $description) {
    if (-not $condition) { throw $description }
    "PASS $description"
}

$keyOne = New-AccessKey
$keyTwo = New-AccessKey
$a = [guid]::NewGuid().ToString('N')
$b = [guid]::NewGuid().ToString('N')
$term = 'word:writng'
$server = $null
try {
    $server = Start-SyncService 0
    $origin = $server.Origin
    if ($DesktopDirectory) {
        Add-Type -LiteralPath (Join-Path $DesktopDirectory 'TypeOn.Preferences.dll')
        Add-Type -LiteralPath (Join-Path $DesktopDirectory 'WritingAssistant.Engine.dll')
        $client = [TypeOn.Preferences.PreferenceSyncClient]::new()
        $first = [TypeOn.Preferences.PreferenceAccount]::Create($origin, 'one')
        $second = [TypeOn.Preferences.PreferenceAccount]::Create($origin, 'two')
        $profilePath = Join-Path $DataDirectory 'desktop-fixture'
        $profiles = [WritingAssistant.Engine.PreferenceProfiles]::new($profilePath)
        $profiles.Switch($first)
        function Invoke-DesktopExchange($account, $key) {
            $client.ExchangeAsync($account, $key, $profiles.State, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
        }
        try {
            $null = Invoke-DesktopExchange $first $keyTwo
            throw 'Wrong account key was accepted.'
        } catch [System.Net.Http.HttpRequestException] {
            Assert-Check ([int]$_.Exception.StatusCode -eq 401) 'Desktop client rejects a different account key'
        }
    }
    $original = @{ $term = @(@{ clock = @{ $a = 1 }; value = 'Writng' }) }
    $null = Send-Replica one $keyOne $original
    $snapshot = Send-Replica one $keyOne @{}
    Assert-Check ($snapshot[$term][0].value -eq 'Writng') 'Both replicas start with the same dictionary entry'
    $port = ([uri]$origin).Port
    Stop-SyncService $server
    $server = $null
    try {
        $null = Send-Replica one $keyOne @{}
        throw 'Stopped service remained reachable.'
    } catch [System.Net.Http.HttpRequestException] {
        'PASS Service unreachable while both replicas edit offline'
    }

    if ($DesktopDirectory) {
        $profiles.Set('word:typesync', 'TypeSync')
        try {
            $null = Invoke-DesktopExchange $first $keyOne
            throw 'Desktop sync reached a stopped service.'
        } catch [System.Net.Http.HttpRequestException] {
            $profiles = [WritingAssistant.Engine.PreferenceProfiles]::new($profilePath)
            Assert-Check ($profiles.State.Read().Options.PersonalWords -contains 'TypeSync') 'Desktop profile survives an offline restart'
        }
    }

    $offlineA = @{
        $term = @(@{ clock = @{ $a = 2 }; value = $null })
        dialect = @(@{ clock = @{ $a = 1 }; value = 'en-GB' })
    }
    $offlineB = @{
        $term = @(@{ clock = @{ $a = 1; $b = 1 }; value = 'WRITNG' })
        dialect = @(@{ clock = @{ $b = 1 }; value = 'en-CA' })
        punctuation = @(@{ clock = @{ $b = 1 }; value = 'off' })
    }
    $server = Start-SyncService $port
    $persisted = Send-Replica one $keyOne @{}
    Assert-Check ($persisted[$term][0].value -eq 'Writng') 'Service state survives a process restart'
    $null = Send-Replica one $keyOne $offlineB
    $joined = Send-Replica one $keyOne $offlineA
    $retried = Send-Replica one $keyOne $offlineB
    Assert-Check ($joined[$term].Count -eq 2 -and @($joined[$term] | Where-Object { $null -eq $_.value }).Count -eq 1) 'Concurrent add and delete retain the deletion record'
    Assert-Check ($retried[$term].Count -eq 2 -and $retried.dialect.Count -eq 2 -and $retried.punctuation[0].value -eq 'off') 'Reconnect and replay preserve both versions and combine independent settings'
    $null = Send-Replica two $keyOne @{} 401
    $null = Send-Replica one (New-AccessKey) @{} 401
    $other = Send-Replica two $keyTwo @{}
    Assert-Check ($other.Count -eq 0) 'Account credentials and records are isolated'
    $restore = @{ $term = @(@{ clock = @{ $a = 2; $b = 2 }; value = 'Writng' }) }
    $null = Send-Replica one $keyOne $restore
    $final = Send-Replica one $keyOne $offlineA
    Assert-Check ($final[$term].Count -eq 1 -and $final[$term][0].value -eq 'Writng') 'Intentional add after receiving the deletion survives stale replay'
    if ($DesktopDirectory) {
        $reply = Invoke-DesktopExchange $first $keyOne
        Assert-Check ($profiles.Merge($first, $reply) -and $profiles.State.Read().Options.PersonalWords -contains 'Writng') 'Desktop merges remote changes after reconnecting'
        $fromReplica = Send-Replica one $keyOne @{}
        Assert-Check ($fromReplica['word:typesync'][0].value -eq 'TypeSync') 'Second replica sees the offline desktop edit'
        $profiles.Switch($second)
        $otherReply = Invoke-DesktopExchange $second $keyTwo
        Assert-Check ($profiles.Merge($second, $otherReply) -and !$profiles.Merge($first, $reply) -and
            $profiles.State.Entries.Count -eq 0) 'Account switch rejects the old sync response'
        $profiles.Switch($null)
        $reopened = [WritingAssistant.Engine.PreferenceProfiles]::new($profilePath)
        Assert-Check ($null -eq $reopened.Active -and $reopened.State.Entries.Count -eq 0) 'Sign-out restores the local profile on restart'
    }
} finally {
    Stop-SyncService $server
}
