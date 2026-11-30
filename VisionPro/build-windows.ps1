[CmdletBinding()]
param(
    [string]$OpenCvBuild,
    [string]$OutputRoot = (Join-Path $PSScriptRoot 'dist'),
    [ValidateRange(1,32)][int]$Jobs = 6,
    [ValidateRange(1,1000000)][int]$Cycles = 10000,
    [ValidateSet('Build','Publish')][string]$Mode = 'Publish'
)

$ErrorActionPreference = 'Stop'
$env:VSLANG = '1033'
$root = $PSScriptRoot
. (Join-Path $root 'scripts/common.ps1')
$repo = (Resolve-Path (Join-Path $root '..')).Path
$lock = Get-Content -LiteralPath (Join-Path $root 'build-lock.json') -Raw | ConvertFrom-Json
function Run([string]$program, [string[]]$arguments) {
    $command = Get-Command $program -CommandType Application -ErrorAction Stop | Select-Object -First 1
    Write-Host "RUN $program $($arguments -join ' ')"
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    & $command.Source @arguments 2>&1 | ForEach-Object { Write-Host $_ }
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) { throw "$program failed ($exitCode)" }
}
function Assert-Equal($actual, $expected, [string]$name) {
    if ($actual -ne $expected) { throw "$name mismatch: '$actual' expected '$expected'" }
}
function Cache-Value([string]$path, [string]$key) {
    $line = Get-Content -LiteralPath $path | Where-Object { $_ -match ('^' + [regex]::Escape($key) + ':[^=]+=') } | Select-Object -First 1
    if (-not $line) { throw "CMake cache missing $key" }
    return ($line -split '=',2)[1]
}
function Get-ToolVersion([string]$program) {
    $command = Get-Command $program -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $command) { return $null }
    $output = & $command.Source --version 2>$null
    return (($output | Select-Object -First 1) -replace '^[A-Za-z]+ version ','').Trim()
}
function Add-PinnedToolPath([string]$toolCache) {
    # build-lock.json 釘選的 CMake/Ninja 位於 .build/tool-cache，預設不在 PATH。
    # 僅在 PATH 上找不到「符合釘選版號」的工具時，才把快取目錄加進本次工作階段的 PATH。
    $lockTools = Get-Content -LiteralPath (Join-Path $root 'build-lock.json') -Raw | ConvertFrom-Json
    $candidates = @(
        @{ Name = 'cmake'; Dir = Join-Path $toolCache 'cmake-4.3.1/extract/cmake-4.3.1-windows-x86_64/bin'; Pinned = $lockTools.cmake },
        @{ Name = 'ninja'; Dir = Join-Path $toolCache 'ninja-src'; Pinned = $lockTools.ninja }
    )
    foreach ($tool in $candidates) {
        $onPath = Get-ToolVersion $tool.Name
        if ($onPath -eq $tool.Pinned) { continue }
        $local = Join-Path $tool.Dir ($tool.Name + '.exe')
        if (-not (Test-Path -LiteralPath $local -PathType Leaf)) {
            throw "$($tool.Name) $($tool.Pinned) is neither on PATH nor in .build/tool-cache ($local)."
        }
        $localVersion = Get-ToolVersion $local
        if ($localVersion -ne $tool.Pinned) {
            throw "$($tool.Name) in .build/tool-cache is '$localVersion'; build-lock.json pins '$($tool.Pinned)'."
        }
        Write-Host "Using pinned $($tool.Name) from $($tool.Dir) (PATH had '$onPath')"
        $env:Path = $tool.Dir + ';' + $env:Path
    }
}
$stage = New-VisionEvidenceDirectory $OutputRoot ($Mode.ToLowerInvariant())
$statusFile = Join-Path $stage 'build-status.txt'
'IN_PROGRESS - DEVELOPMENT ONLY' | Set-Content -LiteralPath $statusFile -Encoding utf8
Start-Transcript -Path (Join-Path $stage 'build.log') -ErrorAction Stop | Out-Null
Push-Location $root
try {
    $sourcePaths = @('CMakeLists.txt','cmake','modules','3rdparty','include','hal','platforms','apps/vision-workbench-csharp/native/bridge_support.h','apps/vision-workbench-csharp/native/calibration_bridge.cpp')
    & git -C $repo diff --quiet $lock.openCvCommit -- @sourcePaths
    if ($LASTEXITCODE -ne 0) { throw "OpenCV source differs from pinned commit $($lock.openCvCommit)." }
    $untracked = & git -C $repo ls-files --others --exclude-standard -- @sourcePaths
    if ($LASTEXITCODE -ne 0 -or $untracked) { throw 'Untracked OpenCV source files are not permitted.' }
    Assert-Equal ((& dotnet --version).Trim()) $lock.dotnetSdk 'SDK'
    $build = Join-Path $root '.build'
    Add-PinnedToolPath (Join-Path $build 'tool-cache')
    Assert-Equal (((& cmake --version)[0]) -replace '^cmake version ','') $lock.cmake 'CMake'
    Assert-Equal ((& ninja --version).Trim()) $lock.ninja 'Ninja'
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw 'MSVC x64 is required.' }
    & (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Host
    Assert-Equal $env:VCToolsVersion.TrimEnd('\') $lock.msvcToolset 'MSVC toolset'
    Assert-Equal $env:WindowsSDKVersion.TrimEnd('\') $lock.windowsSdk 'Windows SDK'
    $ninja = (Get-Command ninja.exe | Select-Object -First 1).Source
    $generator = @('-G','Ninja',"-DCMAKE_MAKE_PROGRAM=$ninja",'-DCMAKE_BUILD_TYPE=Release')
    if (-not $OpenCvBuild) {
        $OpenCvBuild = Join-Path $build 'opencv'
        $existingNativeCache = Join-Path $build 'native/CMakeCache.txt'
        if (-not (Test-Path -LiteralPath (Join-Path $OpenCvBuild 'CMakeCache.txt')) -and
            (Test-Path -LiteralPath $existingNativeCache -PathType Leaf)) {
            $cachedOpenCv = Cache-Value $existingNativeCache 'OpenCV_DIR'
            if ($cachedOpenCv -and $cachedOpenCv -notmatch '-NOTFOUND$') { $OpenCvBuild = $cachedOpenCv }
        }
    }
    $OpenCvBuild = [IO.Path]::GetFullPath($OpenCvBuild)
    if (-not (Test-Path -LiteralPath (Join-Path $OpenCvBuild 'CMakeCache.txt') -PathType Leaf)) {
        if ($PSBoundParameters.ContainsKey('OpenCvBuild') -and $PSBoundParameters['OpenCvBuild']) {
            throw "Specified OpenCV cache is missing: $OpenCvBuild/CMakeCache.txt"
        }
        if ($OpenCvBuild -ne (Join-Path $build 'opencv') -or (Test-Path -LiteralPath $OpenCvBuild)) {
            throw "Existing OpenCV cache is missing or incomplete: $OpenCvBuild. No cache was reconfigured."
        }
        $args = @('-S',$repo,'-B',$OpenCvBuild,'-DCMAKE_ASM_COMPILER=cl.exe',
            '-DCMAKE_CXX_FLAGS_RELEASE=/O1 /Ob1 /DNDEBUG',
            '-DBUILD_LIST=core,imgproc,imgcodecs,objdetect,calib,video',
            '-DBUILD_SHARED_LIBS=OFF','-DBUILD_WITH_STATIC_CRT=ON',
            '-DBUILD_TESTS=OFF','-DBUILD_PERF_TESTS=OFF','-DBUILD_EXAMPLES=OFF',
            '-DBUILD_opencv_apps=OFF','-DBUILD_JAVA=OFF','-DBUILD_opencv_python3=OFF',
            '-DWITH_IPP=OFF','-DWITH_ITT=OFF','-DWITH_OPENCL=OFF',
            '-DWITH_FFMPEG=OFF','-DWITH_MSMF=OFF','-DWITH_DSHOW=OFF','-DWITH_WIN32UI=OFF',
            '-DWITH_OPENEXR=OFF','-DWITH_TIFF=OFF','-DWITH_WEBP=OFF','-DWITH_JASPER=OFF',
            '-DWITH_OPENJPEG=OFF','-DWITH_AVIF=OFF','-DWITH_GDAL=OFF','-DWITH_LAPACK=OFF',
            '-DWITH_FREETYPE=OFF','-DWITH_HARFBUZZ=OFF','-DCPU_DISPATCH=',
            '-DBUILD_ZLIB=ON','-DBUILD_JPEG=ON','-DBUILD_PNG=ON')
        Run cmake ($args + $generator)
    }
    $OpenCvBuild = (Resolve-Path -LiteralPath $OpenCvBuild).Path
    $cache = Join-Path $OpenCvBuild 'CMakeCache.txt'
    Assert-Equal ((Cache-Value $cache 'CMAKE_HOME_DIRECTORY').Replace('/','\')) $repo 'OpenCV source directory'
    Assert-Equal (Cache-Value $cache 'CMAKE_BUILD_TYPE') 'Release' 'OpenCV build type'
    Assert-Equal (Cache-Value $cache 'CMAKE_GENERATOR') 'Ninja' 'OpenCV generator'
    Assert-Equal (Cache-Value $cache 'BUILD_SHARED_LIBS') 'OFF' 'OpenCV link mode'
    Assert-Equal (Cache-Value $cache 'BUILD_WITH_STATIC_CRT') 'ON' 'OpenCV CRT'
    $actualModules = Cache-Value $cache 'BUILD_LIST'
    if ($actualModules -ne 'core,imgproc,imgcodecs,objdetect,calib,video') {
        throw "OpenCV cache '$cache' BUILD_LIST='$actualModules'; expected 'core,imgproc,imgcodecs,objdetect,calib,video'. Existing cache was not reconfigured; use an independently prepared pinned cache."
    }
    Assert-Equal (Cache-Value $cache 'CMAKE_CXX_FLAGS_RELEASE') '/O1 /Ob1 /DNDEBUG' 'OpenCV compiler flags'
    foreach ($key in @('WITH_IPP','WITH_ITT','WITH_OPENCL','WITH_FFMPEG','WITH_MSMF','WITH_DSHOW','WITH_WIN32UI','WITH_OPENEXR','WITH_TIFF','WITH_WEBP','WITH_JASPER','WITH_OPENJPEG','WITH_AVIF','WITH_GDAL','WITH_LAPACK','WITH_FREETYPE','WITH_HARFBUZZ')) {
        Assert-Equal (Cache-Value $cache $key) 'OFF' $key
    }
    Run cmake @('--build',$OpenCvBuild,'--parallel',"$Jobs")
    $nativeBuild = Join-Path $build 'native'
    Run cmake (@('-S',(Join-Path $root 'Native'),'-B',$nativeBuild,"-DOpenCV_DIR=$OpenCvBuild",'-DBUILD_TESTING=ON') + $generator)
    $compilerConfig = Get-ChildItem (Join-Path $nativeBuild 'CMakeFiles') -Recurse -Filter CMakeCXXCompiler.cmake | Select-Object -First 1
    $compiler = [regex]::Match((Get-Content $compilerConfig.FullName -Raw),'set\(CMAKE_CXX_COMPILER_VERSION "([^"]+)"\)').Groups[1].Value
    Assert-Equal $compiler $lock.msvcCompiler 'MSVC compiler'
    Run cmake @('--build',$nativeBuild,'--parallel',"$Jobs")
    Run ctest @('--test-dir',$nativeBuild,'--output-on-failure','--no-tests=error',
        '--output-log',(Join-Path $stage 'ctest.log'),'--output-junit',(Join-Path $stage 'ctest.xml'))
    $bridge = Join-Path $nativeBuild 'VisionPro.Native.dll'
    $project = Join-Path $root 'src/Vision.App/Vision.App.csproj'
    $solution = Join-Path $root 'VisionPro.sln'
    $issuer = Join-Path $root 'tools/LicenseIssuer/LicenseIssuer.csproj'
    Run dotnet @('restore',$project,'-r','win-x64','--locked-mode','-p:SelfContained=false',
        '-p:WarningsAsErrors=NU1903%3BNU1904','--nologo')
    Run dotnet @('restore',$issuer,'--nologo')
    Run dotnet @('build',$solution,'-c','Release','--no-restore',"-p:NativeBridgePath=$bridge",
        '-p:WarningsAsErrors=NU1903%3BNU1904','--nologo')
    if ($Mode -eq 'Build') {
        $exe = Get-VisionExecutable $root ''
        $fixtures = Get-VisionFixtures $root $exe $nativeBuild
        $null = Invoke-VisionVerification -ExePath $exe -Report (Join-Path $stage 'verification.txt') -Kind Test -Cycles $Cycles -Fixtures $fixtures
        'PASS - DEVELOPMENT BUILD; OFFLINE VERIFICATION ONLY; NOT A COMMERCIAL RELEASE' | Set-Content -LiteralPath $statusFile -Encoding utf8
        Write-Output $stage
        return
    }
    $publish = Join-Path $stage 'VisionPro'
    New-Item -ItemType Directory -Path $publish | Out-Null
    Run dotnet @('restore',$project,'-r','win-x64','--locked-mode','-p:SelfContained=true',"-p:RuntimeFrameworkVersion=$($lock.runtime)",
        '-p:WarningsAsErrors=NU1903%3BNU1904','--nologo')
    # 將已知高危漏洞視為建置錯誤，不靜默抑制 NuGet audit。
    Run dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--no-restore',
        '-o',$publish,"-p:RuntimeFrameworkVersion=$($lock.runtime)","-p:NativeBridgePath=$bridge",
        '-p:WarningsAsErrors=NU1903%3BNU1904','--nologo')
    $examples = Join-Path $publish 'examples'
    New-Item -ItemType Directory -Path $examples | Out-Null
    foreach ($fixture in @('quality_codes_fixture.png','quality_codes_undecoded.png')) {
        Copy-Item -LiteralPath (Join-Path $nativeBuild $fixture) -Destination $examples
    }
    $report = Join-Path $stage 'verification.txt'
    $exe = Get-VisionExecutable $root (Join-Path $publish 'VisionPro.exe')
    $fixtures = Get-VisionFixtures $root $exe $examples
    $null = Invoke-VisionVerification -ExePath $exe -Report $report -Kind Benchmark -Cycles $Cycles -Fixtures $fixtures
    Copy-Item (Join-Path $root 'README.md') $publish
    Copy-Item (Join-Path $root 'build-lock.json') $publish
    Copy-Item (Join-Path $root 'recipe-schema.xsd') $publish
    if (Test-Path -LiteralPath (Join-Path $root 'docs') -PathType Container) {
        Copy-Item -LiteralPath (Join-Path $root 'docs') -Destination $publish -Recurse
    }
    @(
        'VisionPro - DEVELOPMENT BUILD / UNSIGNED'
        'Verified locally: pinned native build, CTest, Release solution, self-contained offline AOI verification.'
        "Offline verification cycles: $Cycles"
        'NOT_RUN: Visual Studio Designer, clean Windows installation, physical equipment, customer acceptance.'
        'Not approved for commercial release. No installer or digital signature is included.'
    ) | Set-Content -LiteralPath (Join-Path $publish 'RELEASE-NOTES.txt') -Encoding utf8
    Copy-Item -LiteralPath $report -Destination (Join-Path $publish 'verification.txt')
    Copy-Item -LiteralPath (Join-Path $stage 'ctest.xml') -Destination (Join-Path $publish 'ctest.xml')
    $licenses = Join-Path $publish 'licenses'
    New-Item -ItemType Directory $licenses | Out-Null
    $notices = @{ 'OpenCV.txt'='LICENSE'; 'libjpeg-turbo.md'='3rdparty\libjpeg-turbo\LICENSE.md'; 'libpng.txt'='3rdparty\libpng\LICENSE'; 'zlib.txt'='3rdparty\zlib\README' }
    foreach ($notice in $notices.GetEnumerator()) {
        Copy-Item (Join-Path $repo $notice.Value) (Join-Path $licenses $notice.Key)
    }
    $lockFile = Join-Path $root 'src/Vision.App/packages.lock.json'
    Copy-Item $lockFile $publish
    $packages = (Get-Content $lockFile -Raw | ConvertFrom-Json).dependencies.'net10.0-windows7.0'
    $packageFolder = ((& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*','').Trim()
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $packageFolder -PathType Container)) {
        throw 'NuGet global packages directory could not be determined.'
    }
    # Include package license text when embedded. NuGet license expressions are recorded separately.
    $components = @(foreach ($p in $packages.PSObject.Properties) {
        $folder = Join-Path (Join-Path $packageFolder $p.Name.ToLowerInvariant()) $p.Value.resolved
        $nuspec = Get-ChildItem $folder -Filter '*.nuspec' | Select-Object -First 1
        if (-not $nuspec) { throw "Missing NuGet package metadata: $($p.Name)" }
        [xml]$meta = Get-Content -LiteralPath $nuspec.FullName
        $license = [string]$meta.package.metadata.license.'#text'
        Get-ChildItem $folder -File | Where-Object { $_.Name -match '^(license|notice|thirdparty)' } | ForEach-Object {
            Copy-Item $_.FullName (Join-Path $licenses ($p.Name + '-' + $_.Name))
        }
        [ordered]@{ type='library'; name=$p.Name; version=$p.Value.resolved; purl="pkg:nuget/$($p.Name)@$($p.Value.resolved)"; description="NuGet license: $license" }
    })
    $components += @(
        [ordered]@{ type='library'; name='OpenCV'; version=$lock.openCvVersion; description="Source commit $($lock.openCvCommit)" },
        [ordered]@{ type='library'; name='libjpeg-turbo'; description='Vendored in pinned OpenCV source' },
        [ordered]@{ type='library'; name='libpng'; description='Vendored in pinned OpenCV source' },
        [ordered]@{ type='library'; name='zlib'; description='Vendored in pinned OpenCV source' },
        [ordered]@{ type='framework'; name='.NET Windows Desktop Runtime'; version=$lock.runtime }
    )
    [ordered]@{ bomFormat='CycloneDX'; specVersion='1.5'; version=1; components=$components } |
        ConvertTo-Json -Depth 10 | Set-Content (Join-Path $publish 'bom.json') -Encoding utf8
    [ordered]@{ releaseStatus='DEVELOPMENT_ONLY'; openCvCommit=$lock.openCvCommit; abi=$lock.nativeAbi; sdk=$lock.dotnetSdk; runtime=$lock.runtime;
        compiler=$compiler; cycles=$Cycles; applicationVersion=(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion;
        files=@(Get-ChildItem $publish -File -Recurse | ForEach-Object {
            @{ name=$_.FullName.Substring($publish.Length + 1).Replace('\','/'); sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
        }) } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $publish 'build-manifest.json') -Encoding utf8
    $zip = Join-Path $stage 'VisionPro-DEVELOPMENT-Windows-x64.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,($zip + '.tmp'))
    $hash = (Get-FileHash -LiteralPath ($zip + '.tmp') -Algorithm SHA256).Hash
    "$hash *$([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ascii
    Move-Item -LiteralPath ($zip + '.tmp') -Destination $zip
    Copy-Item -LiteralPath (Join-Path $publish 'bom.json') -Destination (Join-Path $stage 'bom.json')
    'PASS - DEVELOPMENT PACKAGE; OFFLINE VERIFICATION ONLY; NOT A COMMERCIAL RELEASE' | Set-Content -LiteralPath $statusFile -Encoding utf8
    Write-Output $zip
}
catch {
    "FAIL - DEVELOPMENT ONLY: $($_.Exception.Message)" | Set-Content -LiteralPath $statusFile -Encoding utf8
    throw
}
finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
