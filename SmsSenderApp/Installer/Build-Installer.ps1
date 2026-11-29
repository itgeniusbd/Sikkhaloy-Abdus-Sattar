# Same as AttendanceDevice\Installer\Build-Installer.ps1
# Version bumps, Release build, then one Setup.exe (Inno Setup).
param(
    [string]$Configuration = "Release",
    [string]$InnoSetupPath = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [switch]$BumpVersion
)

$ErrorActionPreference = "Stop"
$installerDir = $PSScriptRoot
$projectRoot = Split-Path -Parent $installerDir
$projectFile = Join-Path $projectRoot "SmsSenderApp.csproj"
$versionFile = Join-Path $installerDir "app.version"
$assemblyInfo = Join-Path $projectRoot "Properties\AssemblyInfo.cs"

function Get-AppVersion {
    if (-not (Test-Path $versionFile)) { return "1.0.1" }
    return (Get-Content $versionFile -Raw).Trim()
}

function Set-AppVersion([string]$Version) {
    Set-Content -Path $versionFile -Value $Version -NoNewline
}

function Bump-AppVersion([string]$Version) {
    $parts = $Version.Split('.')
    while ($parts.Length -lt 3) { $parts += "0" }
    $parts[2] = ([int]$parts[2] + 1).ToString()
    return ($parts[0..2] -join '.')
}

$appVersion = Get-AppVersion
if ($BumpVersion) {
    $appVersion = Bump-AppVersion $appVersion
    Set-AppVersion $appVersion
    Write-Host "Version bumped to $appVersion" -ForegroundColor Yellow
}

$assemblyVersion = "$appVersion.0"
$ai = Get-Content $assemblyInfo -Raw
$ai = [regex]::Replace($ai, '\[assembly: AssemblyVersion\("[^"]+"\)\]', "[assembly: AssemblyVersion(`"$assemblyVersion`")]")
$ai = [regex]::Replace($ai, '\[assembly: AssemblyFileVersion\("[^"]+"\)\]', "[assembly: AssemblyFileVersion(`"$assemblyVersion`")]")
Set-Content -Path $assemblyInfo -Value $ai -NoNewline

$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
if (-not $msbuild) {
    throw "MSBuild not found. Install Visual Studio, then run this script again."
}

Write-Host "Building SmsSenderApp $appVersion ($Configuration)..." -ForegroundColor Cyan
& $msbuild $projectFile /p:Configuration=$Configuration /p:Platform=AnyCPU /t:Rebuild /v:minimal
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$releaseDir = Join-Path $projectRoot "bin\$Configuration"
if (-not (Test-Path (Join-Path $releaseDir "SmsSenderApp.exe"))) {
    throw "Build failed: SmsSenderApp.exe not found in $releaseDir"
}

if (-not (Test-Path $InnoSetupPath)) {
    Write-Host ""
    Write-Host "Inno Setup not found at:" -ForegroundColor Yellow
    Write-Host "  $InnoSetupPath"
    Write-Host "Release build is ready at:" -ForegroundColor Green
    Write-Host "  $releaseDir"
    Write-Host "Install Inno Setup 6, then compile:" -ForegroundColor Yellow
    Write-Host "  SmsSenderApp\Installer\SikkhaloySmsSender.iss"
    exit 0
}

$issFile = Join-Path $installerDir "SikkhaloySmsSender.iss"
Write-Host "Compiling installer v$appVersion ..." -ForegroundColor Cyan
& $InnoSetupPath "/DMyAppVersion=$appVersion" $issFile
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed." }

$outputDir = Join-Path $installerDir "Output"
Write-Host ""
Write-Host "Installer ready:" -ForegroundColor Green
Get-ChildItem $outputDir -Filter "*Setup*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 3 | ForEach-Object { Write-Host "  $($_.FullName)" }
