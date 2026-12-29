<#
.SYNOPSIS
    Builds and stages a release package of WaveStudio (win-x64) into dist/WaveStudio-win-x64/.
.DESCRIPTION
    Per Spec Section 12.4, FFmpeg bundling defaults to OFF (-IncludeBundledFfmpeg:$false)
    so no GPL/LGPL distribution choice is made implicitly before legal sign-off.
#>
param(
    [switch]$SelfContained,
    [switch]$IncludeBundledFfmpeg,
    [string]$OutputDir = "dist\WaveStudio-win-x64"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    Write-Host "[1/4] Building Rust native engine (release)..."
    cargo build --manifest-path native\Cargo.toml -p wavestudio-ffi --release
    if ($LASTEXITCODE -ne 0) { throw "Rust release build failed." }

    Write-Host "[2/4] Publishing WaveStudio.App (Release, win-x64)..."
    $stageDir = Join-Path $repoRoot $OutputDir
    if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    $scFlag = if ($SelfContained) { "true" } else { "false" }
    dotnet publish src\WaveStudio.App\WaveStudio.App.csproj `
        -c Release `
        -r win-x64 `
        --self-contained $scFlag `
        -o $stageDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

    Write-Host "[3/4] Staging native engine DLL..."
    Copy-Item -Force "native\target\release\wavestudio_engine.dll" (Join-Path $stageDir "wavestudio_engine.dll")

    Write-Host "[4/4] Handling FFmpeg distribution policy (Spec 12.4)..."
    $bundledDir = Join-Path $stageDir "tools\ffmpeg"
    if (-not $IncludeBundledFfmpeg) {
        if (Test-Path $bundledDir) { Remove-Item -Recurse -Force $bundledDir }
        Write-Host "  -> FFmpeg excluded (User-Supplied default). Pass -IncludeBundledFfmpeg only after licensing sign-off."
    } else {
        $srcFfmpeg = Join-Path $repoRoot "tools\ffmpeg"
        if (-not (Test-Path (Join-Path $srcFfmpeg "ffmpeg.exe"))) {
            throw "tools\ffmpeg\ffmpeg.exe not found. Run tools\install-ffmpeg.ps1 first."
        }
        New-Item -ItemType Directory -Path $bundledDir -Force | Out-Null
        Copy-Item -Force (Join-Path $srcFfmpeg "ffmpeg.exe") $bundledDir
        Copy-Item -Force (Join-Path $srcFfmpeg "ffprobe.exe") $bundledDir
        Write-Host "  -> Bundled FFmpeg copied. Verify docs\release\ffmpeg-compliance-checklist.md before shipping!"
    }

    Write-Host "Release staged successfully at: $stageDir"
}
finally {
    Pop-Location
}
