[CmdletBinding()]
param([switch]$NativeOnly, [ValidateSet('Release', 'RelWithDebInfo', 'Debug')][string]$Config = 'RelWithDebInfo', [string]$BuildDir)
# Builds the 32-bit native mod files (d3d9.dll proxy) and, once it exists, the launcher.
# Adapted from DIRT3VR tools/build.ps1. -BuildDir (default build/native) lets tools/package.ps1 build
# its Release files apart from the development build.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$BuildDir) { $BuildDir = Join-Path $root 'build\native' }
$BuildDir = [IO.Path]::GetFullPath($BuildDir)
& "$PSScriptRoot/bootstrap.ps1"
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio C++ x86 build tools are required.' }
$cmake = Join-Path $vs 'Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe'
$ninja = Join-Path $vs 'Common7/IDE/CommonExtensions/Microsoft/CMake/Ninja/ninja.exe'
$python = (Get-Command python -ErrorAction Stop).Source
if (!(Test-Path -LiteralPath $cmake)) { $cmake = (Get-Command cmake -ErrorAction Stop).Source }
if (!(Test-Path -LiteralPath $ninja)) { $ninja = (Get-Command ninja -ErrorAction Stop).Source }
New-Item -ItemType Directory -Force -Path (Split-Path $BuildDir -Parent) | Out-Null
# A fixed batch file imports MSVC's x86 environment. It does not manipulate files.
$batch = @"
@echo off
call "$vs\VC\Auxiliary\Build\vcvars32.bat" >nul
if errorlevel 1 exit /b 1
"$cmake" -S "$root" -B "$BuildDir" -G Ninja -DCMAKE_MAKE_PROGRAM="$ninja" -DCMAKE_BUILD_TYPE=$Config -DPython3_EXECUTABLE="$python"
if errorlevel 1 exit /b 1
"$cmake" --build "$BuildDir" --parallel 8
exit /b %errorlevel%
"@
$batchPath = Join-Path (Split-Path $BuildDir -Parent) 'native-build.cmd'
[IO.File]::WriteAllText($batchPath, $batch, [Text.Encoding]::ASCII)
& $env:ComSpec /d /c $batchPath
if ($LASTEXITCODE) { throw 'Native build failed.' }

# The launcher's controller reader and desktop neural helper are 64-bit like the launcher: their own
# CMake tree beside the renderer's (build/native -> build/native-input).
$inputDir = "$BuildDir-input"
$inputBatch = @"
@echo off
call "$vs\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
"$cmake" -S "$root\input" -B "$inputDir" -G Ninja -DCMAKE_MAKE_PROGRAM="$ninja" -DCMAKE_BUILD_TYPE=$Config
if errorlevel 1 exit /b 1
"$cmake" --build "$inputDir" --parallel 8
exit /b %errorlevel%
"@
$inputBatchPath = Join-Path (Split-Path $BuildDir -Parent) 'input-build.cmd'
[IO.File]::WriteAllText($inputBatchPath, $inputBatch, [Text.Encoding]::ASCII)
& $env:ComSpec /d /c $inputBatchPath
if ($LASTEXITCODE) { throw '64-bit controller reader or desktop helper build failed.' }

$launcher = Join-Path $root 'launcher/rFactor1VR.csproj'
if (!$NativeOnly -and (Test-Path -LiteralPath $launcher)) {
    & dotnet build $launcher -c Release --nologo "-p:NativeBin=$BuildDir\bin" "-p:InputBin=$inputDir\bin"
    if ($LASTEXITCODE) { throw 'Launcher build failed.' }
}
