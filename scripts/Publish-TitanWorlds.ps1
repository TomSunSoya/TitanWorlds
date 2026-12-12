#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Verify')][switch]$Verify,
    [Parameter(Mandatory, ParameterSetName = 'Publish')][switch]$Publish,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256
)

$ErrorActionPreference = 'Stop'
$arguments = @('-B', (Join-Path $PSScriptRoot 'publish_titanworlds.py'))
if ($Verify) { $arguments += '--verify' }
if ($Publish) { $arguments += '--publish' }
if ($ExpectedSha256) { $arguments += @('--expected-sha256', $ExpectedSha256) }
& python @arguments
if ($LASTEXITCODE -ne 0) { throw "Titan Worlds release checks failed (exit $LASTEXITCODE)." }
