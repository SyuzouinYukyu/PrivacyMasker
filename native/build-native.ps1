param(
    [Parameter(Mandatory)] [string]$Upstream,
    [string]$BuildDirectory = (Join-Path (Split-Path $PSScriptRoot) 'artifacts\native'),
    [ValidateRange(1, 64)] [int]$Jobs = 8
)
$ErrorActionPreference = 'Stop'
$Upstream = [IO.Path]::GetFullPath($Upstream)
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
$leptSource = Join-Path $Upstream 'leptonica-1.87.0'
$leptBuild = Join-Path $BuildDirectory 'lept'
$leptInstall = Join-Path $BuildDirectory 'prefix'
$bridge = Join-Path $BuildDirectory 'bridge'
$tess = Join-Path $Upstream 'tesseract-5.5.4'
$webp = Join-Path $Upstream 'libwebp-1.6.0'
$cmakeSettings = @(
    "-DCMAKE_PROJECT_INCLUDE=$(Join-Path $PSScriptRoot 'msvc-release.cmake')",
    "-DPM_UPSTREAM_ROOT:PATH=$Upstream", "-DPM_NATIVE_ROOT:PATH=$PSScriptRoot"
)

function Invoke-Cmake {
    & cmake @args
    if ($LASTEXITCODE -ne 0) { throw 'The native build failed.' }
}

$leptonicaArguments = @(
    '-S', $leptSource, '-B', $leptBuild, '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release',
    '-DCMAKE_TRY_COMPILE_CONFIGURATION=Release', '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW',
    '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded', "-DCMAKE_INSTALL_PREFIX=$leptInstall",
    '-DBUILD_SHARED_LIBS=OFF', '-DSW_BUILD=OFF', '-DENABLE_ZLIB=OFF', '-DENABLE_PNG=OFF',
    '-DENABLE_GIF=OFF', '-DENABLE_JPEG=OFF', '-DENABLE_TIFF=OFF', '-DENABLE_WEBP=OFF', '-DENABLE_OPENJPEG=OFF'
)
Invoke-Cmake @leptonicaArguments @cmakeSettings
Invoke-Cmake --build $leptBuild -j $Jobs
Invoke-Cmake --install $leptBuild
$bridgeArguments = @(
    '-S', $PSScriptRoot, '-B', $bridge, '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release',
    '-DCMAKE_TRY_COMPILE_CONFIGURATION=Release', "-DCMAKE_PREFIX_PATH=$leptInstall",
    "-DLEPTONICA_PREFIX=$leptInstall", "-DTESSERACT_SOURCE=$tess", "-DWEBP_SOURCE=$webp"
)
Invoke-Cmake @bridgeArguments @cmakeSettings
Invoke-Cmake --build $bridge --target PrivacyMaskerNative -j $Jobs

$dll = Join-Path $bridge 'PrivacyMaskerNative.dll'
$bytes = [IO.File]::ReadAllBytes($dll)
$narrow = [Text.Encoding]::UTF8.GetString($bytes)
$wide = [Text.Encoding]::Unicode.GetString($bytes, 0, $bytes.Length - ($bytes.Length % 2))
$wideUnaligned = [Text.Encoding]::Unicode.GetString($bytes, 1, ($bytes.Length - 1) - (($bytes.Length - 1) % 2))
foreach ($root in @($Upstream, $PSScriptRoot, $BuildDirectory)) {
    foreach ($path in @($root.Replace('/', '\'), $root.Replace('\', '/'))) {
        foreach ($content in @($narrow, $wide, $wideUnaligned)) {
            if ($content.Contains($path, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'The native DLL contains an absolute build path. Check the compiler and build settings.'
            }
        }
    }
}
if ($narrow -notmatch 'tesseract-5\.5\.4[/\\]src[/\\][a-z]+[/\\][\w.-]+\.(?:cpp|h)\x00') {
    throw 'The native DLL lacks the expected relative Tesseract diagnostic paths.'
}
Get-FileHash -LiteralPath $dll

