[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$PublishDirectory,
    [string]$OutputRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/installer'),
    [string]$IsccPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')

function Require-File([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Required file missing: $Path" }
}
function Assert-PayloadName([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name) -or $Name.Contains('\') -or $Name.Contains(':')) { throw "Unsafe payload path: $Name" }
    foreach ($part in $Name.Split('/')) {
        if ($part -in @('', '.', '..') -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
            $part -match '(?i)^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') { throw "Unsafe payload path: $Name" }
    }
    if ($Name -match '(?i)LicenseIssuer|private[-_ ]?key|secret[-_ ]?key|(^|/)(Config|Recipes|Results|Logs|Reports|Backup|Recovery|tools|run-[^/]+)(/|$)|\.(pem|pfx|p12|key|snk|pvk|der|pkcs8|jks|keystore|kdbx|sqlite|db)$') {
        throw "Prohibited customer package payload: $Name"
    }
}
function Get-SafeFiles([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point not permitted: $($item.FullName)" }
        if ($item.PSIsContainer) { Get-SafeFiles $item.FullName }
        else { $item }
    }
}
function Assert-X64Pe([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object IO.BinaryReader($stream)
    try {
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) { throw "Invalid PE: $Path" }
        $stream.Position = 60
        $offset = $reader.ReadInt32()
        if ($offset -lt 64 -or $offset -gt $stream.Length - 6) { throw "Invalid PE header: $Path" }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw "Expected x64 PE: $Path" }
    } finally { $reader.Dispose() }
}
function Find-InnoCompiler([string]$ExplicitPath) {
    if ($ExplicitPath) {
        $candidate = (Resolve-Path -LiteralPath $ExplicitPath).Path
        Require-File $candidate
        if ([IO.Path]::GetFileName($candidate) -ne 'ISCC.exe') { throw 'Expected Inno Setup ISCC.exe.' }
        return $candidate
    }
    $command = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    foreach ($base in @($env:LOCALAPPDATA, [Environment]::GetEnvironmentVariable('ProgramFiles(x86)'), $env:ProgramFiles)) {
        if (-not $base) { continue }
        foreach ($relative in @('Inno Setup 6/ISCC.exe','Programs/Inno Setup 6/ISCC.exe')) {
            $candidate = Join-Path $base $relative
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    throw 'BLOCKED: Inno Setup ISCC.exe not installed or not found. Supply -IsccPath to an existing compiler.'
}

$source = (Resolve-Path -LiteralPath $PublishDirectory).Path
if (-not (Test-Path -LiteralPath $source -PathType Container)) { throw 'PublishDirectory must be the VisionPro payload directory.' }
if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'PublishDirectory must not be a reparse point.' }
$source = $source.TrimEnd('\','/')
$publishStage = Split-Path -Parent $source
$status = Join-Path $publishStage 'build-status.txt'
$manifestPath = Join-Path $source 'build-manifest.json'
$reportPath = Join-Path $source 'verification.txt'
$ctestPath = Join-Path $source 'ctest.xml'
$zip = Join-Path $publishStage 'VisionPro-DEVELOPMENT-Windows-x64.zip'
$required = @('VisionPro.exe','VisionPro.dll','VisionPro.Native.dll','VisionPro.runtimeconfig.json','VisionPro.deps.json','coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll','System.Windows.Forms.dll','build-manifest.json','build-lock.json','bom.json','RELEASE-NOTES.txt','verification.txt','ctest.xml')
foreach ($name in $required) { Require-File (Join-Path $source $name) }
Require-File $status
Require-File $zip
Require-File ($zip + '.sha256')
if ((Get-Content -LiteralPath $status -Raw -Encoding UTF8).Trim() -ne 'PASS - DEVELOPMENT PACKAGE; OFFLINE VERIFICATION ONLY; NOT A COMMERCIAL RELEASE') {
    throw 'Publish build status is not PASS DEVELOPMENT PACKAGE. Run scripts/publish.ps1 first.'
}
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$expectedHash = (Get-Content -LiteralPath ($zip + '.sha256') -Raw).Trim()
if ($expectedHash -ne "$zipHash *$([IO.Path]::GetFileName($zip))") { throw 'Publish ZIP SHA-256 does not match.' }
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$pin = Get-Content -LiteralPath (Join-Path $root 'build-lock.json') -Raw | ConvertFrom-Json
if ($manifest.releaseStatus -ne 'DEVELOPMENT_ONLY' -or $manifest.openCvCommit -ne $pin.openCvCommit -or
    $manifest.sdk -ne $pin.dotnetSdk -or $manifest.runtime -ne $pin.runtime -or
    $manifest.compiler -ne $pin.msvcCompiler -or $manifest.abi -ne $pin.nativeAbi -or $manifest.cycles -lt 1) {
    throw 'Publish manifest does not match the pinned development build.'
}
$report = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8
if ($report -notmatch '(?m)^TOTAL PASS=[1-9][0-9]*; FAIL=0\r?$' -or $report -match '(?m)^FAIL ' -or
    $report -notmatch "(?m)^BENCH .*mismatched=0; persisted=$($manifest.cycles)\r?$") {
    throw 'Offline verification report is missing, incomplete, or failed.'
}
$settings = New-Object Xml.XmlReaderSettings
$settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
$settings.XmlResolver = $null
$reader = [Xml.XmlReader]::Create($ctestPath,$settings)
try { $ctest = New-Object Xml.XmlDocument; $ctest.XmlResolver = $null; $ctest.Load($reader) }
finally { $reader.Dispose() }
$cases = @($ctest.SelectNodes('//testcase'))
if ($cases.Count -eq 0 -or $ctest.SelectNodes('//testcase/failure | //testcase/error | //testcase/skipped').Count -ne 0) {
    throw 'CTest report contains no tests or has failing/skipped tests.'
}
$version = [string]$manifest.applicationVersion
if ($version -notmatch '^\d+(\.\d+){1,3}([+-][A-Za-z0-9.-]+)?$') { throw "Invalid product version: $version" }

$expected = @{}
foreach ($entry in $manifest.files) {
    $name = [string]$entry.name
    Assert-PayloadName $name
    if ($name -eq 'build-manifest.json' -or $expected.ContainsKey($name) -or [string]$entry.sha256 -notmatch '^[a-fA-F0-9]{64}$') {
        throw "Invalid or duplicate manifest entry: $name"
    }
    $expected.Add($name,[string]$entry.sha256)
}
foreach ($name in $required) {
    if ($name -ne 'build-manifest.json' -and -not $expected.ContainsKey($name)) { throw "Required payload not in manifest: $name" }
}
$manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
$expected.Add('build-manifest.json',$manifestHash)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $seen = @{}
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName.Replace('\','/')
        if ($name.EndsWith('/')) {
            Assert-PayloadName ($name.TrimEnd('/'))
            continue
        }
        Assert-PayloadName $name
        if ($seen.ContainsKey($name) -or -not $expected.ContainsKey($name)) { throw "Unexpected ZIP entry: $name" }
        $seen.Add($name,$true)
        $stream = $entry.Open()
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
        finally { $sha.Dispose(); $stream.Dispose() }
        if ($actual -ne $expected[$name]) { throw "ZIP entry SHA-256 mismatch: $name" }
    }
    if ($seen.Count -ne $expected.Count) { throw 'ZIP is missing manifested payload files.' }
} finally { $archive.Dispose() }

$compiler = Find-InnoCompiler $IsccPath
$outputBase = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if ($outputBase.Equals($source,[StringComparison]::OrdinalIgnoreCase) -or
    $outputBase.StartsWith($source + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'OutputRoot must be outside the published payload.' }
$stage = New-VisionEvidenceDirectory $outputBase 'installer-development'
$statusFile = Join-Path $stage 'installer-status.txt'
$payload = Join-Path $stage 'payload'
New-Item -ItemType Directory -Path $payload | Out-Null
'IN_PROGRESS - DEVELOPMENT ONLY' | Set-Content -LiteralPath $statusFile -Encoding utf8
try {
    # Compile only from an independent snapshot and recheck each copied file.
    $seen = @{}
    foreach ($file in Get-SafeFiles $source) {
        $name = $file.FullName.Substring($source.Length + 1).Replace('\','/')
        Assert-PayloadName $name
        if ($seen.ContainsKey($name) -or -not $expected.ContainsKey($name)) { throw "Unexpected payload file: $name" }
        $seen.Add($name,$true)
        $target = Join-Path $payload ($name.Replace('/','\'))
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $expected[$name]) { throw "Payload SHA-256 mismatch: $name" }
    }
    if ($seen.Count -ne $expected.Count) { throw 'Published directory is missing manifested files.' }
    Assert-X64Pe (Join-Path $payload 'VisionPro.exe')
    Assert-X64Pe (Join-Path $payload 'VisionPro.Native.dll')
    Assert-X64Pe (Join-Path $payload 'coreclr.dll')
    $iss = Join-Path $root 'installer/VisionPro.iss'
    Require-File $iss
    $compileOutput = Join-Path $stage 'compiler-output'
    New-Item -ItemType Directory -Path $compileOutput | Out-Null
    $compilerArgs = @("/DPayloadDir=$payload","/DPackageOutputDir=$compileOutput","/DProductVersion=$version",$iss)
    $compileLog = Join-Path $stage 'installer-build.log'
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    & $compiler @compilerArgs 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $compileLog | Out-Host
    $rc = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($rc -ne 0) { throw "ISCC failed ($rc); see $compileLog" }
    $setup = Join-Path $stage 'VisionPro-DEVELOPMENT-Windows-x64-Setup.exe'
    $compiledSetup = Join-Path $compileOutput ([IO.Path]::GetFileName($setup))
    Require-File $compiledSetup
    if ((Get-AuthenticodeSignature -LiteralPath $compiledSetup).Status -ne 'NotSigned') { throw 'Expected unsigned development installer.' }
    $hash = (Get-FileHash -LiteralPath $compiledSetup -Algorithm SHA256).Hash
    "$hash *$([IO.Path]::GetFileName($setup))" | Set-Content -LiteralPath ($setup + '.sha256') -Encoding ascii
    $licenseNote = 'Compiler commercial-use licensing requires independent verification.'
    if (Select-String -LiteralPath $compileLog -Pattern 'Non-commercial use only' -SimpleMatch -Quiet) {
        $licenseNote = 'BLOCKED commercial release: compiler reports Non-commercial use only.'
    }
    Move-Item -LiteralPath $compiledSetup -Destination $setup
    @("Source ZIP SHA256=$zipHash","Source manifest SHA256=$manifestHash","Offline cycles=$($manifest.cycles)","Compiler=$compiler",
        $licenseNote,
        'PASS - DEVELOPMENT INSTALLER COMPILED; UNSIGNED; INSTALL/UPGRADE/UNINSTALL NOT_RUN; NOT A COMMERCIAL RELEASE') |
        Set-Content -LiteralPath $statusFile -Encoding utf8
    Write-Output $setup
} catch {
    "FAIL - DEVELOPMENT ONLY: $($_.Exception.Message)" | Set-Content -LiteralPath $statusFile -Encoding utf8
    throw
}

