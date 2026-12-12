<#
.SYNOPSIS
Builds the installer, portable ZIP, Open-rFactor source ZIP and SHA256SUMS.txt.

.DESCRIPTION
Builds the 32-bit renderer (d3d9.dll) in Release from source, publishes the launcher with its
version, channel, build time and source revision stamped, and stages them as rFactor1VR\ with the
README, CHANGELOG, third-party licenses and a package.json of SHA-256 hashes. It then writes
rFactor1VR-<version>.zip, rFactor1VR-<version>-Setup.exe (Inno Setup 7), the engine source ZIP and SHA256SUMS.txt to
artifacts\packages\<version>-<time>.

The source must be committed: a package records its commit. -AllowDirty packages uncommitted
changes for local testing only; its revision is marked <commit>-dirty (or "uncommitted" before the
first commit) and it must not be published.
The top CHANGELOG.md section must be for -Version; it becomes the installer's release notes.
Adapted from GRIDAUTOSPORTVR tools/Package.ps1.

.EXAMPLE
pwsh -File tools\package.ps1 -Version 0.1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidateSet('Stable', 'Experimental')][string]$Channel = 'Experimental',
    [string]$InnoCompiler = "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    [switch]$AllowDirty
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
# Tool output goes to build\package\package.log; it is shown only when a step fails.
$build = Join-Path $root 'build\package'
$log = Join-Path $build 'package.log'
New-Item -ItemType Directory -Path $build -Force | Out-Null
Set-Content -LiteralPath $log -Value "rFactor 1 VR package log $(Get-Date -Format o)" -Encoding utf8
function Invoke-Checked([string]$what, [scriptblock]$command) {
    Add-Content -LiteralPath $log -Value "`n== $what" -Encoding utf8
    $global:LASTEXITCODE = 0
    & $command *>&1 | Add-Content -LiteralPath $log -Encoding utf8
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath $log -Tail 40 | Write-Host
        throw "$what failed (exit $LASTEXITCODE). Full log: $log"
    }
}

# Source revision: every package names the commit it was built from.
$commit = git -C $root rev-parse --verify --quiet --short=12 HEAD 2>$null
if ($LASTEXITCODE -or -not $commit) { $commit = $null }
$dirty = (-not $commit) -or [bool](git -C $root status --porcelain --untracked-files=normal)
if ($dirty -and -not $AllowDirty) {
    throw 'The working tree has uncommitted changes (or no commit yet). Commit them, or pass -AllowDirty for a local test package (marked -dirty; never publish it).'
}
$revision = if (-not $commit) { 'uncommitted' } elseif ($dirty) { "$commit-dirty" } else { $commit }

# Release notes: the top CHANGELOG section, which must describe this version.
$changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'))
$section = [regex]::Match($changelog, '(?ms)^## (?<head>[^\r\n]+)\r?\n(?<body>.*?)(?=^## |\z)')
if (-not $section.Success -or $section.Groups['head'].Value -notmatch ('^' + [regex]::Escape($Version) + '(\s|$)')) {
    throw "The top CHANGELOG.md section must start with '## $Version'."
}
$openXr = Join-Path $root '.deps\OpenXR-SDK'
$minHook = Join-Path $root '.deps\minhook'
if (-not (Test-Path -LiteralPath $InnoCompiler)) { throw "Inno Setup 7 compiler not found: $InnoCompiler" }

$builtUtc = [DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm') + ' UTC'
$output = Join-Path $root ("artifacts\packages\$Version-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$stage = Join-Path $output 'rFactor1VR'
New-Item -ItemType Directory -Path "$stage\renderer", "$stage\licenses\OpenXR", "$stage\licenses\MinHook", "$stage\licenses\SharpCompress", "$stage\licenses\WebView2" -Force | Out-Null
Write-Host "Packaging rFactor 1 VR $Version $Channel ($revision) into $output"

# The 32-bit renderer, built in Release from the current source, apart from the development build.
# (build.ps1 also runs bootstrap.ps1, which fetches the pinned MinHook and OpenXR SDK if missing.)
$native = Join-Path $build 'native'
Invoke-Checked 'Native Release build' { pwsh -NoProfile -File (Join-Path $root 'tools\build.ps1') -NativeOnly -Config Release -BuildDir $native }
Copy-Item -LiteralPath (Join-Path $native 'bin\d3d9.dll') -Destination "$stage\renderer"
# The launcher's 64-bit controller reader, built by the same build.ps1 run beside the renderer.
Copy-Item -LiteralPath "$native-input\bin\driving_input.dll" -Destination $stage
# No NVIDIA redistributables. Only our own helper and the MIT caller shim.
Copy-Item -LiteralPath "$native-input\bin\rFactor1VR-neural.exe", "$native-input\bin\nvngx.dll_rfactor1vr.dll", "$native-input\bin\rf1vr-neural-surface.dll" -Destination "$stage\renderer"
New-Item -ItemType Directory -Path "$stage\licenses\Neural" -Force | Out-Null
Copy-Item -LiteralPath "$root\neural\third_party\nr-caller\LICENSE" -Destination "$stage\licenses\Neural\LICENSE.txt"
Copy-Item -LiteralPath "$root\neural\THIRD_PARTY_NOTICES.md" -Destination "$stage\licenses\Neural"
foreach ($required in @((Join-Path $openXr 'LICENSE'), (Join-Path $minHook 'LICENSE.txt'))) {
    if (-not (Test-Path -LiteralPath $required)) { throw "License file not found: $required" }
}

# Launcher, stamped for Help / About. Its renderer\d3d9.dll content item points at the Release build.
$publish = Join-Path $build 'launcher'
if (Test-Path -LiteralPath $publish) {
    if ((Resolve-Path -LiteralPath $publish).Path -ne (Join-Path $root 'build\package\launcher')) { throw 'Unexpected publish directory.' }
    Remove-Item -LiteralPath $publish -Recurse -Force
}
Invoke-Checked 'Launcher publish' {
    dotnet publish (Join-Path $root 'launcher\rFactor1VR.csproj') -c Release -o $publish --nologo -v q `
        "-p:Version=$Version" "-p:ReleaseChannel=$Channel" "-p:BuildUtc=$builtUtc" "-p:BuildRevision=$revision" "-p:NativeBin=$native\bin" "-p:InputBin=$native-input\bin"
}
Copy-Item -LiteralPath (Join-Path $publish 'rFactor1VR.exe') -Destination $stage
$stamped = (Get-Item -LiteralPath "$stage\rFactor1VR.exe").VersionInfo.ProductVersion
if (-not $stamped.StartsWith($Version)) { throw "The launcher reports version '$stamped', not $Version." }

Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'CHANGELOG.md') -Destination $stage
# The OpenXR loader and MinHook are linked into d3d9.dll; SharpCompress and the WebView2 SDK (Get mods) into the launcher.
Copy-Item -LiteralPath (Join-Path $openXr 'LICENSE') -Destination "$stage\licenses\OpenXR\LICENSE.txt"
Get-ChildItem -LiteralPath (Join-Path $openXr 'LICENSES') -File | Copy-Item -Destination "$stage\licenses\OpenXR"
Copy-Item -LiteralPath (Join-Path $minHook 'LICENSE.txt') -Destination "$stage\licenses\MinHook\LICENSE.txt"
Copy-Item -LiteralPath (Join-Path $root 'installer\licenses\SharpCompress-LICENSE.txt') -Destination "$stage\licenses\SharpCompress\LICENSE.txt"
Copy-Item -LiteralPath (Join-Path $root 'installer\licenses\WebView2-LICENSE.txt') -Destination "$stage\licenses\WebView2\LICENSE.txt"

$engineSource = Join-Path $output "rFactor1VR-$Version-Open-rFactor-source.zip"
Invoke-Checked 'Open-rFactor Vulkan and OpenXR build' { pwsh -NoProfile -File (Join-Path $root 'tools\build-openrfactor.ps1') }
Invoke-Checked 'Open-rFactor runtime and corresponding source' { python (Join-Path $root 'openrfactor\package.py') $stage $engineSource }

$utf8 = New-Object System.Text.UTF8Encoding($false)
$files = [ordered]@{}
Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
    $files[$_.FullName.Substring($stage.Length + 1).Replace('\', '/')] = (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()
}
$inventory = [ordered]@{
    schema = 1; product = 'rFactor 1 VR'; version = $Version; channel = $Channel; revision = $revision; builtUtc = $builtUtc
    supportedGame = [ordered]@{ appId = 339790; build = '1.255'; exeSha256 = '84cb37a9e8e63abaf057af6e4aa2011125a9e915bfbe1f160afc2da0d19d1466' }
    supportedBuilds = @(
        [ordered]@{ name = 'Steam 1.255'; appId = 339790; exeSha256 = '84cb37a9e8e63abaf057af6e4aa2011125a9e915bfbe1f160afc2da0d19d1466' }
        [ordered]@{ name = '1.255 (2007)'; exeSha256 = '0d7e79b03036952175fbbf1a4fd81e7347e2e207815389a02d096533830686c7' }
    )
    files = $files
}
[IO.File]::WriteAllText("$stage\package.json", ($inventory | ConvertTo-Json -Depth 4), $utf8)

$notes = Join-Path $output 'ReleaseNotes.txt'
[IO.File]::WriteAllText($notes, "rFactor 1 VR $Version $Channel`r`n`r`n" + $section.Groups['body'].Value.Trim().Replace("`r`n", "`n").Replace("`n", "`r`n") + "`r`n", $utf8)

$zip = Join-Path $output "rFactor1VR-$Version.zip"
Compress-Archive -LiteralPath $stage -DestinationPath $zip
Invoke-Checked 'Installer compilation' { & $InnoCompiler /Q "/DStage=$stage" "/DPackageVersion=$Version" "/DReleaseNotes=$notes" (Join-Path $root 'installer\rFactor1VR.iss') }
$setup = Join-Path $output "rFactor1VR-$Version-Setup.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw "The installer was not written: $setup" }
# LF line endings: `sha256sum -c` reads a CR as part of the file name.
$sums = Get-Item -LiteralPath $setup, $zip, $engineSource | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant() + '  ' + $_.Name + "`n"
}
[IO.File]::WriteAllText((Join-Path $output 'SHA256SUMS.txt'), -join $sums, [Text.Encoding]::ASCII)

if ($dirty) { Write-Warning "Test package from uncommitted changes ($revision). Do not publish it." }
Write-Output "Installer: $setup"
Write-Output "Portable ZIP: $zip"
Write-Output "Open-rFactor source: $engineSource"
Write-Output "Checksums: $(Join-Path $output 'SHA256SUMS.txt')"
