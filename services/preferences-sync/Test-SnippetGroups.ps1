param([Parameter(Mandatory)][string]$DataDirectory)

$ErrorActionPreference = 'Stop'
$DataDirectory = [IO.Path]::GetFullPath($DataDirectory)
if (Test-Path -LiteralPath $DataDirectory) { throw 'Use a new directory for this test.' }
New-Item -ItemType Directory -Path $DataDirectory | Out-Null
$service = Join-Path $PSScriptRoot 'bin/Release/net10.0/TypeOn.Preferences.Sync.exe'
if (!(Test-Path -LiteralPath $service)) { throw 'Build the Release sync service first.' }

function Assert-Check($condition, $description) {
    if (!$condition) { throw $description }
    "PASS $description"
}

function Write-Policy($groups) {
    $stage = Join-Path $DataDirectory 'appsettings.next.json'
    @{ SnippetGroups = $groups; Logging = @{ LogLevel = @{ Default = 'Warning'; 'Microsoft.Hosting.Lifetime' = 'Information' } } } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $stage
    [IO.File]::Move($stage, (Join-Path $DataDirectory 'appsettings.json'), $true)
}

$groups = @{
    alpha = @{ Members = @{ writer = 'editor'; reader = 'reader' } }
    beta = @{ Members = @{ other = 'editor' } }
}
Write-Policy $groups
$keys = @{}
$info = [Diagnostics.ProcessStartInfo]::new($service)
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.WorkingDirectory = $DataDirectory
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.ArgumentList.Add('--urls')
$info.ArgumentList.Add('http://127.0.0.1:0')
$info.Environment['DataDirectory'] = $DataDirectory
foreach ($id in @('writer', 'reader', 'other')) {
    $key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $keys[$id] = $key
    $info.Environment["AccountKeys__$id"] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
}

function Request-Group($account, $expected, $suffix = '', [hashtable]$body = $null, $credentialAccount = $account) {
    $request = @{
        Uri = "$origin/v1/snippets/$account$suffix"
        Headers = @{ Authorization = "Bearer $($keys[$credentialAccount])" }
        SkipHttpErrorCheck = $true
        TimeoutSec = 5
    }
    if ($null -ne $body) {
        $request.Method = 'Put'
        $request.ContentType = 'application/json'
        $request.Body = $body | ConvertTo-Json -Compress
    }
    $result = Invoke-WebRequest @request
    if ([int]$result.StatusCode -ne $expected) { throw "Expected $expected for $account, got $($result.StatusCode)." }
    if ($result.Headers['Cache-Control'] -notcontains 'no-store') { throw 'Group responses must not be cached.' }
    if ($expected -eq 200) { return $result.Content | ConvertFrom-Json -AsHashtable }
}

$server = [Diagnostics.Process]::Start($info)
try {
    $origin = $null
    for ($i = 0; $i -lt 12; $i++) {
        $line = $server.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($null -eq $line) { throw $server.StandardError.ReadToEnd() }
        if ($line -match 'Now listening on: (http://127\.0\.0\.1:\d+)') { $origin = $Matches[1]; break }
    }
    if (!$origin) { throw 'The isolated service did not start.' }

    $alpha = @{ id = [guid]::NewGuid().ToString(); name = 'Alpha reply'; keyword = 'alpha'; template = 'Alpha only {{name}}.'; version = 0 }
    $beta = @{ id = [guid]::NewGuid().ToString(); name = 'Beta reply'; keyword = 'beta'; template = 'Beta only {{date}}.'; version = 0 }
    $alphaPath = "/alpha/$($alpha.id)"
    $betaPath = "/beta/$($beta.id)"
    $published = Request-Group writer 200 $alphaPath $alpha
    Assert-Check ($published.version -eq 1) 'An editor publishes a versioned approved response'
    $null = Request-Group other 200 $betaPath $beta
    $null = Request-Group reader 403 $alphaPath $alpha
    $null = Request-Group other 404 $alphaPath $alpha
    $null = Request-Group reader 401 '' $null other
    $readerView = Request-Group reader 200
    $secondGroup = Request-Group other 200
    Assert-Check ($readerView.account -eq 'reader' -and $readerView.groups.Count -eq 1 -and
        !$readerView.groups[0].canEdit -and $readerView.groups[0].snippets[0].template -eq $alpha.template) 'A reader sees only their assigned collection'
    Assert-Check ($secondGroup.groups.Count -eq 1 -and $secondGroup.groups[0].id -eq 'beta' -and
        $secondGroup.groups[0].snippets[0].template -eq $beta.template) 'A second group cannot see the first group or its snippet'
    $alpha.version = 1
    $alpha.template = 'Alpha revised {{name}}.'
    $updated = Request-Group writer 200 $alphaPath $alpha
    $null = Request-Group writer 409 $alphaPath $alpha
    Assert-Check ($updated.version -eq 2 -and (Request-Group reader 200).groups[0].snippets[0].template -eq $alpha.template) 'A versioned update reaches readers and a stale edit cannot overwrite it'

    $groups.alpha.Members.Remove('reader')
    $groups.beta.Members['reader'] = 'reader'
    Write-Policy $groups
    for ($i = 0; $i -lt 24; $i++) {
        $readerView = Request-Group reader 200
        if ($readerView.groups.Count -eq 1 -and $readerView.groups[0].id -eq 'beta') { break }
        Start-Sleep -Milliseconds 250
    }
    Assert-Check ($readerView.groups.Count -eq 1 -and $readerView.groups[0].id -eq 'beta' -and
        $readerView.groups[0].snippets[0].template -eq $beta.template) 'A live policy sync removes revoked membership and shows the newly assigned collection'
    $null = Request-Group reader 404 $alphaPath $alpha
} finally {
    if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
    $server.Dispose()
}
