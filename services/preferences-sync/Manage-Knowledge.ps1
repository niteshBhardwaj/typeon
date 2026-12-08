#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Read', 'Admin', 'Import', 'Revoke')][string]$Action,
    [Parameter(Mandatory)][uri]$Origin,
    [Parameter(Mandatory)][ValidatePattern('\A[a-z0-9_-]{1,64}\z')][string]$Account,
    [securestring]$AccessKey,
    [string]$List,
    [ValidatePattern('\A[a-z0-9_-]{1,64}\z')][string]$TermId,
    [long]$ExpectedVersion = -1
)

$ErrorActionPreference = 'Stop'
if (!$Origin.IsAbsoluteUri -or $Origin.AbsolutePath -ne '/' -or $Origin.Query -or $Origin.Fragment -or $Origin.UserInfo -or
    !($Origin.Scheme -eq 'https' -or ($Origin.Scheme -eq 'http' -and $Origin.IsLoopback))) {
    throw 'Use an HTTPS service origin or an HTTP loopback development service.'
}
$path = "v1/knowledge/$Account"
if ($Action -ne 'Read') { $path += '/' + $Action.ToLowerInvariant() }
$request = @{
    Uri = [uri]::new($Origin, $path)
    Authentication = 'Bearer'
    MaximumRedirection = 0
    TimeoutSec = 10
}
if ($Action -in 'Import', 'Revoke') {
    if ($ExpectedVersion -lt 0) { throw 'Set ExpectedVersion to the version you reviewed, or 0 for a new catalog.' }
    $payload = @{ expectedVersion = $ExpectedVersion }
    if ($Action -eq 'Import') {
        if (!$List) { throw 'Choose a JSON file containing a term list.' }
        $payload.terms = Get-Content -LiteralPath $List -Raw | ConvertFrom-Json -AsHashtable -NoEnumerate
    } else {
        if (!$TermId) { throw 'Enter the term ID to revoke.' }
        $payload.id = $TermId
    }
    $request.Method = 'Post'
    $request.ContentType = 'application/json'
    $request.Body = ConvertTo-Json -Depth 12 -Compress -InputObject $payload
}
if ($Origin.Scheme -eq 'http') { $request.AllowUnencryptedAuthentication = $true }
if (!$AccessKey) { $AccessKey = Read-Host 'Access key' -AsSecureString }
$request.Token = $AccessKey
Invoke-RestMethod @request
