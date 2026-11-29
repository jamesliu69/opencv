[CmdletBinding()]
param(
    [string]$ExePath,
    [string]$Report,
    [string]$EvidenceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) '.build/evidence'),
    [ValidateRange(1,172800)][int]$Seconds = 28800
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Split-Path -Parent $PSScriptRoot
$exe = Get-VisionExecutable $root $ExePath
if (-not $Report) {
    $Report = Join-Path (New-VisionEvidenceDirectory $EvidenceRoot 'soak') 'soak-report.txt'
}
Invoke-VisionVerification -ExePath $exe -Report $Report -Kind Soak -Seconds $Seconds

