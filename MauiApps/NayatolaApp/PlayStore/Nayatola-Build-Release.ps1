# Nayatola Madrasa signed Release APK + Play AAB (versionName 1.1.0, versionCode 2).
# Prompts for the upload-keystore password; never writes it to a file, the command line, or the transcript.
# Run (PowerShell):
#   powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Users\A.SATTAR-PC\Downloads\Nayatola-Build-Release.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$project = "F:\SIKKHALOY-maui-webview\MauiApps\NayatolaApp\NayatolaApp.csproj"
$keystore = "F:\Keystores\NayatolaApp\nayatola-upload.keystore"
$alias = "nayatola"
$versionName = "1.1.0"
$destApk = "C:\Users\A.SATTAR-PC\Downloads\Nayatola-v$versionName.apk"
$destAab = "C:\Users\A.SATTAR-PC\Downloads\Nayatola-v$versionName-play.aab"
$googleServices = "F:\SIKKHALOY-maui-webview\MauiApps\NayatolaApp\Platforms\Android\google-services.json"
$storeEnv = "NAYATOLA_UPLOAD_STORE_PASS"
$keyEnv = "NAYATOLA_UPLOAD_KEY_PASS"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}
if (-not (Test-Path -LiteralPath $keystore)) {
    throw "Upload keystore not found: $keystore"
}
if (-not (Test-Path -LiteralPath $googleServices)) {
    Write-Host "BLOCKER: Platforms\Android\google-services.json is missing."
    Write-Host "  Firebase project must be sikkhaloy, package com.sikkhaloy.nayatola."
    Write-Host "  In Firebase Console add that Android app, download google-services.json,"
    Write-Host "  and save it as:"
    Write-Host "  $googleServices"
    Write-Host "  Do not invent or copy another school's file. Then run this script again."
    throw "google-services.json not found. FCM voice-call cannot be built without it."
}

Write-Host "Nayatola Madrasa Release APK + Play AAB"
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

$publishRoot = "F:\SIKKHALOY-maui-webview\MauiApps\NayatolaApp\bin\Release\net10.0-android"
$publishDir = Join-Path $publishRoot "publish"

function Invoke-NayatolaPublish {
    param([Parameter(Mandatory=$true)][ValidateSet("apk","aab")][string]$Format)
    $started = Get-Date
    Push-Location (Split-Path -Parent $project)
    try {
        & dotnet publish $project `
            -c Release `
            -f net10.0-android `
            -p:AndroidPackageFormat=$Format `
            -p:AndroidKeyStore=true `
            -p:AndroidSigningKeyStore=$keystore `
            -p:AndroidSigningKeyAlias=$alias `
            -p:AndroidSigningStorePass=env:$storeEnv `
            -p:AndroidSigningKeyPass=env:$keyEnv
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish ($Format) failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }

    $filter = if ($Format -eq "apk") { "*-Signed.apk" } else { "*-Signed.aab" }
    $signed = Get-ChildItem -Path $publishDir, $publishRoot -Filter $filter -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if (-not $signed) {
        $fallback = if ($Format -eq "apk") { "*.apk" } else { "*.aab" }
        $signed = Get-ChildItem -Path $publishDir, $publishRoot -Filter $fallback -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notmatch "idsig" } |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
    }
    if (-not $signed) {
        throw "Publish finished but no .$Format was found under $publishDir"
    }
    if ($signed.LastWriteTime -lt $started.AddMinutes(-1)) {
        throw "Found $($signed.FullName) but it is older than this run. Not copying a stale $Format."
    }
    return $signed
}

try {
    $apk = Invoke-NayatolaPublish -Format apk
    Copy-Item -LiteralPath $apk.FullName -Destination $destApk -Force
    $aab = Invoke-NayatolaPublish -Format aab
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
