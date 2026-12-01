$ErrorActionPreference = "Stop"

$shimDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $shimDir "bin"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$header = Join-Path $shimDir "CandiedViewportProtocol.h"
$shimSrc = Join-Path $shimDir "CandiedViewportShim.cpp"
$injSrc = Join-Path $shimDir "CandiedShimInjector32.cpp"

$outDll64 = Join-Path $outDir "Candied.ViewportShim64.dll"
$outDll32 = Join-Path $outDir "Candied.ViewportShim32.dll"
$outInj32 = Join-Path $outDir "Candied.ShimInjector32.exe"

function Test-UpToDate($target, $sources) {
    if (-not (Test-Path $target)) { return $false }
    $targetTime = (Get-Item $target).LastWriteTimeUtc
    foreach ($s in $sources) {
        if ((Get-Item $s).LastWriteTimeUtc -gt $targetTime) { return $false }
    }
    return $true
}

if ((Test-UpToDate $outDll64 @($header, $shimSrc)) -and
    (Test-UpToDate $outDll32 @($header, $shimSrc)) -and
    (Test-UpToDate $outInj32 @($injSrc))) {
    Write-Host "[NativeShim] All native shim binaries are up-to-date."
    exit 0
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Visual Studio C++ Build Tools are required to build Candied native viewport shim."
}

$vsInstall = & $vswhere -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
if (-not $vsInstall) {
    throw "MSVC C++ x86/x64 toolset not found via vswhere."
}

$msvcRoot = Get-ChildItem (Join-Path $vsInstall "VC\Tools\MSVC") | Sort-Object Name -Descending | Select-Object -First 1
if (-not $msvcRoot) {
    throw "MSVC toolchain directory not found under '$vsInstall'."
}

$sdkRoot = "${env:ProgramFiles(x86)}\Windows Kits\10"
$sdkIncludeRoot = Join-Path $sdkRoot "Include"
$sdkVerDir = Get-ChildItem $sdkIncludeRoot | Where-Object { Test-Path (Join-Path $_.FullName "shared\dxgi1_2.h") } | Sort-Object Name -Descending | Select-Object -First 1
if (-not $sdkVerDir) {
    throw "Windows 10 SDK with dxgi1_2.h not found under '$sdkIncludeRoot'."
}
$sdkVer = $sdkVerDir.Name

function Invoke-ClBuild($arch, $src, $outFile, $isDll, $libs) {
    $clExe = Join-Path $msvcRoot.FullName "bin\Hostx64\$arch\cl.exe"
    if (-not (Test-Path $clExe)) {
        throw "Compiler not found: $clExe"
    }

    $msvcInc = Join-Path $msvcRoot.FullName "include"
    $sdkUcrtInc = Join-Path $sdkRoot "Include\$sdkVer\ucrt"
    $sdkUmInc = Join-Path $sdkRoot "Include\$sdkVer\um"
    $sdkSharedInc = Join-Path $sdkRoot "Include\$sdkVer\shared"

    $msvcLib = Join-Path $msvcRoot.FullName "lib\$arch"
    $sdkUcrtLib = Join-Path $sdkRoot "Lib\$sdkVer\ucrt\$arch"
    $sdkUmLib = Join-Path $sdkRoot "Lib\$sdkVer\um\$arch"

    $objDir = Join-Path $outDir "obj_$arch"
    New-Item -ItemType Directory -Path $objDir -Force | Out-Null

    $args = @(
        "/nologo",
        "/W4",
        "/WX",
        "/O2",
        "/MT",
        "/EHsc",
        "/DUNICODE",
        "/D_UNICODE",
        "/Fo$objDir\",
        "/I$msvcInc",
        "/I$sdkUcrtInc",
        "/I$sdkUmInc",
        "/I$sdkSharedInc"
    )

    if ($isDll) {
        $args += "/LD"
    }

    $args += $src
    $args += "/Fe$outFile"
    $args += "/link"
    $args += "/LIBPATH:$msvcLib"
    $args += "/LIBPATH:$sdkUcrtLib"
    $args += "/LIBPATH:$sdkUmLib"
    if (-not $isDll) {
        $args += "/SUBSYSTEM:WINDOWS"
    }
    $args += $libs

    Write-Host "[NativeShim] Compiling $arch -> $(Split-Path -Leaf $outFile)..."
    & $clExe @args
    if ($LASTEXITCODE -ne 0) {
        throw "MSVC compilation failed for $outFile (exit code $LASTEXITCODE)."
    }

    # Clean up intermediate .exp / .lib beside runtime binaries
    $baseOut = [System.IO.Path]::ChangeExtension($outFile, $null).TrimEnd('.')
    Remove-Item "$baseOut.exp", "$baseOut.lib" -ErrorAction SilentlyContinue
}

$shimLibs = @("kernel32.lib", "user32.lib", "gdi32.lib", "dxgi.lib", "d3d11.lib")
Invoke-ClBuild "x64" $shimSrc $outDll64 $true $shimLibs
Invoke-ClBuild "x86" $shimSrc $outDll32 $true $shimLibs
Invoke-ClBuild "x86" $injSrc $outInj32 $false @("kernel32.lib", "user32.lib", "shell32.lib")

Write-Host "[NativeShim] Built Candied.ViewportShim64.dll, Candied.ViewportShim32.dll, Candied.ShimInjector32.exe cleanly."
