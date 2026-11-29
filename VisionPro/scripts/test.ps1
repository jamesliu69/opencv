[CmdletBinding()]
param(
    [string]$ExePath,
    [string]$Report,
    [string]$EvidenceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) '.build/evidence'),
    [string]$Fixtures,
    [ValidateRange(1,1000000)][int]$Cycles = 100
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Split-Path -Parent $PSScriptRoot
$exe = Get-VisionExecutable $root $ExePath
$Fixtures = Get-VisionFixtures $root $exe $Fixtures
if (-not $Report) {
    $Report = Join-Path (New-VisionEvidenceDirectory $EvidenceRoot 'test') 'test-report.txt'
}
Invoke-VisionVerification -ExePath $exe -Report $Report -Kind Test -Cycles $Cycles -Fixtures $Fixtures

