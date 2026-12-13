# Builds the optional MPL-2.0 engine separately. No game data or Classic binaries are copied.
param([switch]$Upstream, [switch]$SourceBundle)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = if ($SourceBundle) { Join-Path $root 'Open-rFactor' } else { Join-Path $root 'build\open-rfactor-081' }
$tools = Join-Path $root 'build\orf-tools'
$revision = 'ec971ca83e222790629bdb3a2830b2b6d58ca8c6'
$patch = Join-Path $root 'openrfactor\integration.patch'
if ($SourceBundle -and $Upstream) { throw 'The source bundle contains the modified engine.' }
if (!$SourceBundle -and !(Test-Path $source)) {
    git clone --depth 1 --branch v0.8.1 https://github.com/retromodding90/Open-rFactor.git $source
    if ($LASTEXITCODE) { throw 'Open-rFactor checkout failed.' }
}
if (!$SourceBundle -and (git -C $source rev-parse HEAD) -ne $revision) { throw "Expected Open-rFactor v0.8.1 at $revision." }
if (Test-Path "$tools\ziglang\zig.exe") { $env:PYTHONPATH = $tools }
if (Test-Path "$tools\Vulkan\Include\vulkan\vulkan.h") { $env:VULKAN_SDK = "$tools\Vulkan" }
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $tools 'zig-cache'
if (!$env:CMAKE_BUILD_PARALLEL_LEVEL) { $env:CMAKE_BUILD_PARALLEL_LEVEL = '8' }

# Use the Windows trust store for the pinned theme downloads. Verify cached files too.
foreach ($manifest in Get-ChildItem "$source\themes\*\FONTS.txt") {
    $dir = Join-Path "$source\build\pc\release\themefonts" $manifest.Directory.Name
    New-Item -ItemType Directory -Force $dir | Out-Null
    foreach ($line in Get-Content $manifest) {
        if ($line -match '^\s*(#|$)') { continue }
        if ($line -notmatch '^([\w.-]+)\s+([0-9a-f]{64})\s+(https://raw\.githubusercontent\.com/\S+)$') { throw "Unexpected font entry $line" }
        $file = Join-Path $dir $Matches[1]
        $hash = $Matches[2]
        $url = $Matches[3]
        if (!(Test-Path $file) -or (Get-FileHash $file).Hash -ne $hash) {
            curl.exe --fail --silent --show-error --retry 2 $url -o "$file.download"
            if ($LASTEXITCODE -or (Get-FileHash "$file.download").Hash -ne $hash) { throw "Could not verify $url" }
            Move-Item -LiteralPath "$file.download" -Destination $file -Force
        }
    }
}
if ($Upstream) {
    if (git -C $source status --porcelain --untracked-files=no) { throw 'Upstream validation needs an unmodified checkout.' }
} else {
    if (!$SourceBundle) {
        git -C $source apply --reverse --check $patch 2>$null
        if ($LASTEXITCODE) {
            git -C $source apply $patch
            if ($LASTEXITCODE) { throw 'Open-rFactor integration patch did not apply cleanly.' }
        }
    }
    $sdk = Join-Path $root '.deps\OpenXR-SDK'
    $xrBuild = Join-Path $root 'build\orf-xr'
    if (!(Test-Path "$sdk\include\openxr\openxr.h")) { throw 'Run tools/bootstrap.ps1 for the pinned OpenXR SDK first.' }
    cmake -S $sdk -B $xrBuild -G 'Visual Studio 17 2022' -A x64 -DDYNAMIC_LOADER=ON -DBUILD_TESTS=OFF -DBUILD_API_LAYERS=OFF
    if ($LASTEXITCODE) { throw 'OpenXR loader configuration failed.' }
    cmake --build $xrBuild --config Release --target openxr_loader --parallel 6
    if ($LASTEXITCODE) { throw 'OpenXR loader build failed.' }
    $vulkan = Join-Path $source 'platforms\pc\src\vulkan'
    New-Item -ItemType Directory -Force "$vulkan\openxr" | Out-Null
    Copy-Item "$sdk\include\openxr\*.h" "$vulkan\openxr"
    foreach ($name in 'rf1vr.h','rf_scene.c','rf_view.c','rf_view.h','rf_clouds.h','rf_filter.h','rf_filter_app.h','rf_drive_apps.h','rf_weather_app.h','rf_filter_shader.h','rf_air_shader.h','rf_neural_gpu.h','rf_xr.h','rf_xr.c') {
        $inputFile = Join-Path "$root\openrfactor" $name
        $outputFile = if ($name -eq 'rf_xr.c') { Join-Path $vulkan $name } else { Join-Path "$source\game" $name }
        if (!(Test-Path -LiteralPath $outputFile) -or (Get-FileHash $inputFile).Hash -ne (Get-FileHash $outputFile).Hash) {
            Copy-Item -LiteralPath $inputFile -Destination $outputFile
            # Copy-Item preserves source timestamps. Ninja must see a changed embedded shader.
            (Get-Item -LiteralPath $outputFile).LastWriteTimeUtc = [DateTime]::UtcNow
        }
    }
}
& "$source\platforms\pc\build_pc.ps1"
if ($LASTEXITCODE) { throw 'Open-rFactor build failed.' }
$dist = Join-Path $source 'dist\rfpc'
if (!$Upstream) {
    # Verify the engine's own build result. Never override NET_PROTOCOL, RFV_NET_ID or its handshake.
    # The reference is computed from the 131 RFV_NET_IDENTITY inputs in the v0.8.1 source archive.
    $stock = 'rf1vr-mp/1/24/64ca8a7fa8d194e73e0aea7094a630fa877ad6f2ce4bfc9ad96654d84392be3c'
    $binary = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $dist 'rfpc.exe')))
    if (!$binary.Contains($stock)) {
        throw 'Network compatibility changed. Check the upstream protocol and simulation inputs before packaging.'
    }
    Copy-Item "$source\NOTICE","$source\LICENSE" $dist
    Copy-Item "$root\openrfactor\integration.patch","$root\openrfactor\rf_clouds.h","$root\openrfactor\rf_filter.h","$root\openrfactor\rf_filter_app.h","$root\openrfactor\rf_drive_apps.h","$root\openrfactor\rf_weather_app.h","$root\openrfactor\rf_filter_shader.h","$root\openrfactor\rf_air_shader.h","$root\openrfactor\rf_neural_gpu.h","$root\openrfactor\rf1vr.h" $dist
    Copy-Item "$root\openrfactor\rf_scene.c","$root\openrfactor\rf_view.c","$root\openrfactor\rf_view.h" $dist
    Copy-Item "$root\openrfactor\rf_xr.c","$root\openrfactor\rf_xr.h","$xrBuild\src\loader\Release\openxr_loader.dll" $dist
    Copy-Item "$sdk\LICENSE" "$dist\OpenXR-Loader-LICENSE.txt"
    Write-Host "On Drive select Open-rFactor and choose $dist\rfpc.exe"
}
