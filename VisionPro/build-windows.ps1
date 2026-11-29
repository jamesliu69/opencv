[CmdletBinding()]
param(
    [string]$OpenCvBuild,
    [string]$OutputRoot = (Join-Path $PSScriptRoot 'dist'),
    [ValidateRange(1,32)][int]$Jobs = 6,
    [ValidateRange(1,1000000)][int]$Cycles = 10000
)

$ErrorActionPreference = 'Stop'
$env:VSLANG = '1033'
$root = $PSScriptRoot
$repo = (Resolve-Path (Join-Path $root '..')).Path
$lock = Get-Content -LiteralPath (Join-Path $root 'build-lock.json') -Raw | ConvertFrom-Json
function Run([string]$program, [string[]]$arguments) {
    & $program @arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$program failed ($LASTEXITCODE)" }
}
function Assert-Equal($actual, $expected, [string]$name) {
    if ($actual -ne $expected) { throw "$name mismatch: '$actual' expected '$expected'" }
}
function Cache-Value([string]$path, [string]$key) {
    $line = Get-Content -LiteralPath $path | Where-Object { $_ -match ('^' + [regex]::Escape($key) + ':[^=]+=') } | Select-Object -First 1
    if (-not $line) { throw "CMake cache missing $key" }
    return ($line -split '=',2)[1]
}
Push-Location $root
try {
    $sourcePaths = @('CMakeLists.txt','cmake','modules','3rdparty','include','hal','platforms','apps/vision-workbench-csharp/native/bridge_support.h')
    & git -C $repo diff --quiet $lock.openCvCommit -- @sourcePaths
    if ($LASTEXITCODE -ne 0) { throw "OpenCV source differs from pinned commit $($lock.openCvCommit)." }
    $untracked = & git -C $repo ls-files --others --exclude-standard -- @sourcePaths
    if ($LASTEXITCODE -ne 0 -or $untracked) { throw 'Untracked OpenCV source files are not permitted.' }
    Assert-Equal ((& dotnet --version).Trim()) $lock.dotnetSdk 'SDK'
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
    $build = Join-Path $root '.build'
    if (-not $OpenCvBuild) {
        $OpenCvBuild = Join-Path $build 'opencv'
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
    Assert-Equal (Cache-Value $cache 'BUILD_LIST') 'core,imgproc,imgcodecs,objdetect,calib,video' 'OpenCV modules'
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
    Run ctest @('--test-dir',$nativeBuild,'--output-on-failure')
    $bridge = Join-Path $nativeBuild 'WorkbenchVision.dll'
    $project = Join-Path $root 'src/Vision.App/Vision.App.csproj'
    $stage = Join-Path ([IO.Path]::GetFullPath($OutputRoot)) (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $publish = Join-Path $stage 'VisionPro'
    New-Item -ItemType Directory -Path $publish | Out-Null
    Run dotnet @('restore',$project,'-r','win-x64','--locked-mode','-p:SelfContained=true',"-p:RuntimeFrameworkVersion=$($lock.runtime)",'--nologo')
    # 將已知高危漏洞視為建置錯誤，不靜默抑制 NuGet audit。
    Run dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--no-restore',
        '-o',$publish,"-p:RuntimeFrameworkVersion=$($lock.runtime)","-p:NativeBridgePath=$bridge",
        '-p:WarningsAsErrors=NU1903%3BNU1904','--nologo')
    $report = Join-Path $stage 'verification.txt'
    $process = Start-Process -FilePath (Join-Path $publish 'VisionPro.exe') -ArgumentList @('--self-test',('"{0}"' -f $report),"$Cycles") -WindowStyle Hidden -Wait -PassThru
    if (Test-Path $report) { Get-Content $report | Out-Host }
    if ($process.ExitCode -ne 0 -or -not (Test-Path $report)) { throw "Verification failed ($($process.ExitCode))." }
    Copy-Item (Join-Path $root 'README.md') $publish
    Copy-Item (Join-Path $root 'build-lock.json') $publish
    Copy-Item (Join-Path $root 'recipe-schema.json') $publish
    $licenses = Join-Path $publish 'licenses'
    New-Item -ItemType Directory $licenses | Out-Null
    $notices = @{ 'OpenCV.txt'='LICENSE'; 'libjpeg-turbo.md'='3rdparty\libjpeg-turbo\LICENSE.md'; 'libpng.txt'='3rdparty\libpng\LICENSE'; 'zlib.txt'='3rdparty\zlib\README' }
    foreach ($notice in $notices.GetEnumerator()) {
        Copy-Item (Join-Path $repo $notice.Value) (Join-Path $licenses $notice.Key)
    }
    $lockFile = Join-Path $root 'src/Vision.App/packages.lock.json'
    Copy-Item $lockFile $publish
    $packages = (Get-Content $lockFile -Raw | ConvertFrom-Json).dependencies.'net10.0-windows7.0'
    $packageFolder = ((& dotnet nuget locals global-packages --list) -replace '^.*?:\s*','').Trim()
    # Include package license text when embedded. NuGet license expressions are recorded separately.
    $components = @(foreach ($p in $packages.PSObject.Properties) {
        $folder = Join-Path (Join-Path $packageFolder $p.Name.ToLowerInvariant()) $p.Value.resolved
        $nuspec = Get-ChildItem $folder -Filter '*.nuspec' | Select-Object -First 1
        [xml]$meta = Get-Content $nuspec.FullName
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
    [ordered]@{ openCvCommit=$lock.openCvCommit; abi=1; sdk=$lock.dotnetSdk; runtime=$lock.runtime;
        compiler=$compiler; cycles=$Cycles;
        files=@(Get-ChildItem $publish -File | ForEach-Object {
            @{ name=$_.Name; sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash }
        }) } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $publish 'build-manifest.json') -Encoding utf8
    $zip = Join-Path $stage 'VisionPro-Windows-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,$zip)
    Write-Output $zip
}
finally { Pop-Location }
