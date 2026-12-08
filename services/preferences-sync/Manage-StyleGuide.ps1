#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Read', 'History', 'Preview', 'Publish', 'Rollback')][string]$Action,
    [Parameter(Mandatory)][uri]$Origin,
    [Parameter(Mandatory)][ValidatePattern('\A[a-z0-9_-]{1,64}\z')][string]$Account,
    [securestring]$AccessKey,
    [string]$Pack,
    [long]$ExpectedVersion = -1,
    [long]$RestoreVersion = -1
)

$ErrorActionPreference = 'Stop'
if (!$Origin.IsAbsoluteUri -or $Origin.AbsolutePath -ne '/' -or $Origin.Query -or $Origin.Fragment -or $Origin.UserInfo -or
    !($Origin.Scheme -eq 'https' -or ($Origin.Scheme -eq 'http' -and $Origin.IsLoopback))) {
    throw 'Use an HTTPS service origin or an HTTP loopback development service.'
}

$base = [uri]::new($Origin, "v1/style-guides/$Account")
$request = @{
    Uri = $base
    Authentication = 'Bearer'
    MaximumRedirection = 0
    TimeoutSec = 10
}
if ($Origin.Scheme -eq 'http') { $request.AllowUnencryptedAuthentication = $true }
if (!$AccessKey) { $AccessKey = Read-Host 'Access key' -AsSecureString }
$request.Token = $AccessKey

if ($Action -eq 'History') { $request.Uri = [uri]($base.AbsoluteUri + '/history') }
if ($Action -in 'Preview', 'Publish', 'Rollback') {
    $request.Uri = [uri]($base.AbsoluteUri + '/' + $Action.ToLowerInvariant())
    $request.Method = 'Post'
    $request.ContentType = 'application/json'
    if ($Action -ne 'Preview' -and $ExpectedVersion -lt 0) {
        throw 'Set ExpectedVersion to the version you reviewed, or 0 for a first publication.'
    }
    if ($Action -eq 'Rollback') {
        if ($RestoreVersion -lt 1) { throw 'Set RestoreVersion to a revision from History.' }
        $payload = @{ expectedVersion = $ExpectedVersion; restoreVersion = $RestoreVersion }
    }
    else {
        if (!$Pack) { throw 'Choose a JSON guide pack using -Pack.' }
        $packObject = Get-Content -LiteralPath $Pack -Raw | ConvertFrom-Json -AsHashtable
        $payload = if ($Action -eq 'Publish') { @{ expectedVersion = $ExpectedVersion; pack = $packObject } } else { $packObject }
    }
    $request.Body = ConvertTo-Json -Depth 12 -Compress -InputObject $payload
}
Invoke-RestMethod @request
