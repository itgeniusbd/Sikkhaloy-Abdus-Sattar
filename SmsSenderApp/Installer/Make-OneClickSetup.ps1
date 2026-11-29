# এই পিসিতে চালান। Release বিল্ড করে OneClick ফোল্ডার বানায়।
# সার্ভারে সেই ফোল্ডারের Install.cmd ডাবল-ক্লিক।
$ErrorActionPreference = "Stop"
$version = "1.0.1"

$installerDir = $PSScriptRoot
$projectRoot = Split-Path -Parent $installerDir
$projectFile = Join-Path $projectRoot "SmsSenderApp.csproj"
$repoRoot = Split-Path -Parent $projectRoot
$releaseDir = Join-Path $projectRoot "bin\Release"
$outDir = Join-Path $installerDir "OneClick-$version"

function Find-MsBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $path = & $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
        if ($path) { return $path }
    }
    $fallbacks = @(
        "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"
    )
    foreach ($candidate in $fallbacks) {
        if (Test-Path $candidate) { return $candidate }
    }
    return $null
}

Write-Host "SmsSenderApp $version — one-click সেটআপ বানানো" -ForegroundColor Cyan

$msbuild = Find-MsBuild
if (-not $msbuild) { throw "MSBuild পাওয়া যায়নি। Visual Studio 2022 লাগবে।" }
Write-Host "MSBuild: $msbuild" -ForegroundColor Green

$packagesDir = Join-Path $repoRoot "packages"
if (-not (Test-Path (Join-Path $packagesDir "EntityFramework.6.4.4\build\EntityFramework.props"))) {
    $nuget = Join-Path $env:TEMP "nuget.exe"
    if (-not (Test-Path $nuget)) {
        Invoke-WebRequest -Uri "https://dist.nuget.org/win-x86-commandline/latest/nuget.exe" -OutFile $nuget
    }
    $sln = Join-Path $repoRoot "SIKKHALOY.sln"
    if (Test-Path $sln) { & $nuget restore $sln } else { & $nuget restore $projectFile }
}

Get-Process -Name "SmsSenderApp" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "Release বিল্ড..." -ForegroundColor Cyan
& $msbuild $projectFile /t:Rebuild /p:Configuration=Release /p:Platform=AnyCPU /v:minimal
if ($LASTEXITCODE -ne 0) { throw "বিল্ড হয়নি।" }

$built = Join-Path $releaseDir "SmsSenderApp.exe"
if (-not (Test-Path $built)) { throw "SmsSenderApp.exe নেই: $built" }

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

& robocopy $releaseDir $outDir /E /XF *.pdb *.vshost.* /NFL /NDL /NJH /NJS /NC /NS | Out-Null
if ($LASTEXITCODE -ge 8) { throw "কপি হয়নি (robocopy $LASTEXITCODE)।" }

$iconSrc = Join-Path $projectRoot "Resources\Sikkhaloy.ico"
$iconDir = Join-Path $outDir "Resources"
if ((Test-Path $iconSrc) -and -not (Test-Path (Join-Path $iconDir "Sikkhaloy.ico"))) {
    New-Item -ItemType Directory -Path $iconDir -Force | Out-Null
    Copy-Item $iconSrc (Join-Path $iconDir "Sikkhaloy.ico") -Force
}

Copy-Item (Join-Path $installerDir "Install-OneClick.ps1") (Join-Path $outDir "Install.ps1") -Force
@"
@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
if errorlevel 1 pause
"@ | Set-Content -Path (Join-Path $outDir "Install.cmd") -Encoding ASCII

$info = Get-Item $built
Write-Host ""
Write-Host "তৈরি: $outDir" -ForegroundColor Green
Write-Host "ভার্সন 1.0.1  বিল্ড $($info.LastWriteTime)" -ForegroundColor Green
Write-Host "এই ফোল্ডার সার্ভারে কপি করে Install.cmd ডাবল-ক্লিক করুন।" -ForegroundColor White
