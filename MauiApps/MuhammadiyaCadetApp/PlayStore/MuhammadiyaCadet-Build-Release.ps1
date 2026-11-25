# MSUCM (Muhammadiya Cadet) signed Release APK + Play AAB (versionName 1.1.5, versionCode 7).
# Prompts for the upload-keystore password; never writes it to a file, the command line, or the transcript.
# For a test APK only, prefer MuhammadiyaCadet-Build-SignedApk.ps1 (creates the keystore if needed).
# Run (PowerShell):
#   powershell -NoProfile -ExecutionPolicy Bypass -File "F:\SIKKHALOY-maui-webview\MauiApps\MuhammadiyaCadetApp\PlayStore\MuhammadiyaCadet-Build-Release.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$projectDir = "F:\SIKKHALOY-maui-webview\MauiApps\MuhammadiyaCadetApp"
$project = Join-Path $projectDir "MuhammadiyaCadetApp.csproj"
$keystore = "F:\Keystores\MuhammadiyaCadetApp\muhammadiyacadet.keystore"
$alias = "muhammadiyacadet"
$versionName = "1.1.5"
$outputDir = Join-Path $projectDir "Output"
$destApk = Join-Path $outputDir "MSUCM-v$versionName.apk"
$destAab = Join-Path $outputDir "MSUCM-v$versionName-play.aab"
$googleServices = Join-Path $projectDir "Platforms\Android\google-services.json"
$storeEnv = "MSUCM_UPLOAD_STORE_PASS"
$keyEnv = "MSUCM_UPLOAD_KEY_PASS"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}
if (-not (Test-Path -LiteralPath $keystore)) {
    throw "Upload keystore not found: $keystore`nCreate it first with PlayStore\MuhammadiyaCadet-Create-Keystore.ps1 or run MuhammadiyaCadet-Build-SignedApk.ps1."
}
if (-not (Test-Path -LiteralPath $googleServices)) {
    Write-Host "BLOCKER: Platforms\Android\google-services.json is missing."
    Write-Host "  Firebase project must be sikkhaloy, package com.sikkhaloy.muhammadiyacadet."
    Write-Host "  Save the official download as:"
    Write-Host "  $googleServices"
    throw "google-services.json not found. FCM voice-call cannot be built without it."
}

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

Write-Host "MSUCM (Muhammadiya Cadet) Release APK + Play AAB"
Write-Host "  project : $project"
Write-Host "  keystore: $keystore"
Write-Host "  alias   : $alias"
Write-Host "  apk     : $destApk"
Write-Host "  aab     : $destAab"
Write-Host "Enter the upload keystore password (it will not be shown or saved)."
$secure = Read-Host "Password" -AsSecureString
if ($null -eq $secure -or $secure.Length -eq 0) {
    throw "No password was entered."
}

$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    if ([string]::IsNullOrEmpty($plain)) {
        throw "No password was entered."
    }
    Set-Item -Path "Env:$storeEnv" -Value $plain
    Set-Item -Path "Env:$keyEnv" -Value $plain
    $plain = $null
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    $secure = $null
}

$publishRoot = Join-Path $projectDir "bin\Release\net10.0-android"
$publishDir = Join-Path $publishRoot "publish"

function Write-LogTail {
    param([string]$LogPath, [int]$Lines = 50)
    if (-not (Test-Path -LiteralPath $LogPath)) {
        Write-Host "No log file at $LogPath"
        return
    }
    Write-Host ""
    Write-Host "---- last $Lines lines of $LogPath ----"
    Get-Content -LiteralPath $LogPath -Tail $Lines | ForEach-Object { Write-Host $_ }
    Write-Host "---- end of log (full path: $LogPath) ----"
}

function Stop-DotnetBuildServer {
    $log = Join-Path $env:TEMP ("dotnet-build-server-shutdown-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))
    $err = "$log.err"
    try {
        $p = Start-Process -FilePath $dotnet -ArgumentList @("build-server", "shutdown") `
            -Wait -PassThru -NoNewWindow `
            -RedirectStandardOutput $log `
            -RedirectStandardError $err
        if ($null -ne $p -and $p.ExitCode -ne 0) {
            Write-Host "dotnet build-server shutdown exited $($p.ExitCode) (continuing)."
        }
    }
    catch {
        Write-Host "dotnet build-server shutdown failed: $($_.Exception.Message) (continuing)."
    }
}

function Invoke-SignedPublish {
    param([Parameter(Mandatory = $true)][ValidateSet("apk", "aab")][string]$Format)

    $log = Join-Path $env:TEMP ("signed-publish-{0}-{1:yyyyMMdd-HHmmss}.log" -f $Format, (Get-Date))
    $errLog = "$log.err"
    $started = Get-Date
    $argList = @(
        "publish", $project, "-nodeReuse:false", "-p:UseSharedCompilation=false",
        "-c", "Release",
        "-f", "net10.0-android",
        "-p:AndroidPackageFormat=$Format",
        "-p:AndroidKeyStore=true",
        "-p:AndroidSigningKeyStore=$keystore",
        "-p:AndroidSigningKeyAlias=$alias",
        "-p:AndroidSigningStorePass=env:$storeEnv",
        "-p:AndroidSigningKeyPass=env:$keyEnv"
    )

    Write-Host ""
    Write-Host "Publishing $Format (log: $log) ..."
    try {
        $p = Start-Process -FilePath $dotnet -ArgumentList $argList `
            -WorkingDirectory $projectDir `
            -Wait -PassThru -NoNewWindow `
            -RedirectStandardOutput $log `
            -RedirectStandardError $errLog

        $code = 1
        if ($null -ne $p) { $code = $p.ExitCode }
        if ((Test-Path -LiteralPath $errLog) -and ((Get-Item -LiteralPath $errLog).Length -gt 0)) {
            Add-Content -LiteralPath $log -Value "`n---- stderr ----`n"
            Get-Content -LiteralPath $errLog | Add-Content -LiteralPath $log
        }

        if ($code -ne 0) {
            Write-LogTail -LogPath $log
            throw "dotnet publish ($Format) failed with exit code $code."
        }

        $filter = if ($Format -eq "apk") { "*-Signed.apk" } else { "*-Signed.aab" }
        $cutoff = $started.AddMinutes(-1)
        $candidates = @(
            Get-ChildItem -Path $publishDir, $publishRoot -Filter $filter -File -ErrorAction SilentlyContinue |
                Where-Object { $_.LastWriteTime -ge $cutoff } |
                Sort-Object LastWriteTime -Descending
        )
        if ($candidates.Count -eq 0) {
            $fallback = if ($Format -eq "apk") { "*.apk" } else { "*.aab" }
            $candidates = @(
                Get-ChildItem -Path $publishDir, $publishRoot -Filter $fallback -File -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -notmatch "idsig" -and $_.LastWriteTime -ge $cutoff } |
                    Sort-Object LastWriteTime -Descending
            )
        }
        if ($candidates.Count -eq 0) {
            Write-LogTail -LogPath $log
            throw "dotnet publish ($Format) exited 0 but no new .$Format was found under $publishDir (newer than $cutoff)."
        }

        $signed = $candidates[0]
        if ($signed -isnot [System.IO.FileInfo]) {
            throw "Internal error: expected a file, got $($signed.GetType().FullName)."
        }
        return $signed
    }
    finally {
        Stop-DotnetBuildServer
    }
}

function Assert-BuiltFile {
    param($File, [string]$Kind)
    if ($null -eq $File -or $File -isnot [System.IO.FileInfo] -or [string]::IsNullOrWhiteSpace($File.FullName)) {
        throw "Publish did not return a $Kind file object. Not copying."
    }
    if (-not (Test-Path -LiteralPath $File.FullName)) {
        throw "Publish reported $Kind at $($File.FullName) but the file is missing. Not copying."
    }
}

try {
    $apk = Invoke-SignedPublish -Format apk
    Assert-BuiltFile -File $apk -Kind "APK"
    Copy-Item -LiteralPath $apk.FullName -Destination $destApk -Force

    $aab = Invoke-SignedPublish -Format aab
    Assert-BuiltFile -File $aab -Kind "AAB"
    Copy-Item -LiteralPath $aab.FullName -Destination $destAab -Force
}
finally {
    Remove-Item -Path "Env:$storeEnv" -ErrorAction SilentlyContinue
    Remove-Item -Path "Env:$keyEnv" -ErrorAction SilentlyContinue
}

function Show-Artifact([string]$path) {
    $item = Get-Item -LiteralPath $path
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    Write-Host "  path  : $($item.FullName)"
    Write-Host "  size  : $($item.Length) bytes"
    Write-Host "  SHA256: $hash"
    Write-Host "  built : $($item.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')) Asia/Dhaka"
}

Write-Host ""
Write-Host "Signed APK ready."
Show-Artifact $destApk
Write-Host ""
Write-Host "Signed AAB ready."
Show-Artifact $destAab
