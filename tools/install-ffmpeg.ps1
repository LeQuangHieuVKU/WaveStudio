<#
.SYNOPSIS
    Idempotently installs the pinned WaveStudio dev reference FFmpeg 7.1.1 binaries into tools/ffmpeg/.
.PARAMETER Force
    Re-downloads and overwrites existing ffmpeg.exe / ffprobe.exe binaries.
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$version = '7.1.1'
$downloadUrl = "https://github.com/GyanD/codexffmpeg/releases/download/$version/ffmpeg-$version-essentials_build.zip"
$repoRoot = Split-Path -Parent $PSScriptRoot
$targetDir = Join-Path $repoRoot 'tools\ffmpeg'
$ffmpegExe = Join-Path $targetDir 'ffmpeg.exe'
$ffprobeExe = Join-Path $targetDir 'ffprobe.exe'

New-Item -ItemType Directory -Path $targetDir -Force | Out-Null

if (-not $Force -and (Test-Path $ffmpegExe) -and (Test-Path $ffprobeExe)) {
    Write-Host "FFmpeg $version already installed in $targetDir (pass -Force to reinstall)."
    & $ffmpegExe -version | Select-Object -First 1
    exit 0
}

$tempZip = Join-Path $env:TEMP "wavestudio-ffmpeg-$version-$([Guid]::NewGuid().ToString('N')).zip"
$tempExtract = Join-Path $env:TEMP "wavestudio-ffmpeg-$version-$([Guid]::NewGuid().ToString('N'))"

try {
    Write-Host "Downloading FFmpeg $version from $downloadUrl ..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $downloadUrl -OutFile $tempZip -UseBasicParsing

    Write-Host "Extracting archive..."
    Expand-Archive -Path $tempZip -DestinationPath $tempExtract -Force

    $extractedFfmpeg = Get-ChildItem -Path $tempExtract -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1
    $extractedFfprobe = Get-ChildItem -Path $tempExtract -Recurse -Filter 'ffprobe.exe' | Select-Object -First 1

    if ($null -eq $extractedFfmpeg -or $null -eq $extractedFfprobe) {
        throw "Downloaded archive did not contain both ffmpeg.exe and ffprobe.exe."
    }

    Copy-Item -Path $extractedFfmpeg.FullName -Destination $ffmpegExe -Force
    Copy-Item -Path $extractedFfprobe.FullName -Destination $ffprobeExe -Force

    $extractedLicense = Get-ChildItem -Path $tempExtract -Recurse -Filter 'LICENSE' | Select-Object -First 1
    if ($null -ne $extractedLicense) {
        Copy-Item -Path $extractedLicense.FullName -Destination (Join-Path $targetDir 'LICENSE.txt') -Force
    }

    Write-Host "Installed FFmpeg $version into $targetDir"
    & $ffmpegExe -version | Select-Object -First 1
    & $ffprobeExe -version | Select-Object -First 1
}
finally {
    if (Test-Path $tempZip) { Remove-Item -Path $tempZip -Force -ErrorAction SilentlyContinue }
    if (Test-Path $tempExtract) { Remove-Item -Path $tempExtract -Recurse -Force -ErrorAction SilentlyContinue }
}
