# Mission Education Family signed Release APK for testing (versionName 1.0.1).
# If the upload keystore does not exist yet, this script creates it first (you type a new password).
# Then it prompts for that password and publishes a signed APK into the project Output folder.
# The password is never written to a file, the command line, or the transcript.
# Run (PowerShell):
#   powershell -NoProfile -ExecutionPolicy Bypass -File "F:\SIKKHALOY-maui-webview\MauiApps\MissionEducationApp\PlayStore\MissionEducation-Build-SignedApk.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$projectDir = "F:\SIKKHALOY-maui-webview\MauiApps\MissionEducationApp"
$project = Join-Path $projectDir "MissionEducationApp.csproj"
$keystoreDir = "F:\Keystores\MissionEducationApp"
$keystore = Join-Path $keystoreDir "missioneducation-upload.keystore"
$alias = "missioneducation"
$versionName = "1.0.1"
$outputDir = Join-Path $projectDir "Output"
$destApk = Join-Path $outputDir "MissionEducation-v$versionName.apk"
$googleServices = Join-Path $projectDir "Platforms\Android\google-services.json"
$storeEnv = "MISSIONEDUCATION_UPLOAD_STORE_PASS"
$keyEnv = "MISSIONEDUCATION_UPLOAD_KEY_PASS"
$keytool = "C:\Program Files (x86)\Android\openjdk\jdk-17.0.14\bin\keytool.exe"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}
if (-not (Test-Path -LiteralPath $googleServices)) {
    Write-Host "BLOCKER: Platforms\Android\google-services.json is missing."
    Write-Host "  Firebase project must be sikkhaloy, package com.sikkhaloy.missionschool."
    Write-Host "  Save the official download as:"
    Write-Host "  $googleServices"
    throw "google-services.json not found. FCM voice-call cannot be built without it."
}

function Resolve-Keytool {
    if (Test-Path -LiteralPath $script:keytool) {
        return $script:keytool
    }
    $cmd = Get-Command keytool -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }
    throw "keytool not found at $script:keytool and not on PATH."
}

if (-not (Test-Path -LiteralPath $keystore)) {
    $kt = Resolve-Keytool
    New-Item -ItemType Directory -Force -Path $keystoreDir | Out-Null
    Write-Host "Upload keystore not found. Creating PKCS12 upload keystore..."
    Write-Host "  file   : $keystore"
    Write-Host "  alias  : $alias"
    Write-Host "  dname  : CN=Mission Education Family"
    Write-Host "keytool will now ask for a new password twice. Type it yourself; it will not appear on screen."
    Write-Host "Write the password down and keep this file safe. Play updates must use the same key."
    & $kt -genkeypair -alias $alias -keyalg RSA -keysize 2048 -validity 10000 -storetype PKCS12 -dname "CN=Mission Education Family" -keystore $keystore
    if ($LASTEXITCODE -ne 0) { throw "keytool failed with exit $LASTEXITCODE" }
    if (-not (Test-Path -LiteralPath $keystore)) {
        throw "keytool exited 0 but the keystore file was not created: $keystore"
    }
    Write-Host "Keystore created."
    Write-Host ""
}

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

Write-Host "Mission Education Family signed Release APK"
Write-Host "  project : $project"
Write-Host "  keystore: $keystore"
Write-Host "  alias   : $alias"
Write-Host "  apk     : $destApk"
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

function Invoke-SignedPublishApk {
    $log = Join-Path $env:TEMP ("signed-publish-apk-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))
    $errLog = "$log.err"
    $started = Get-Date
    $argList = @(
        "publish", $project, "-nodeReuse:false", "-p:UseSharedCompilation=false",
        "-c", "Release",
        "-f", "net10.0-android",
        "-p:AndroidPackageFormat=apk",
        "-p:AndroidKeyStore=true",
        "-p:AndroidSigningKeyStore=$keystore",
        "-p:AndroidSigningKeyAlias=$alias",
        "-p:AndroidSigningStorePass=env:$storeEnv",
        "-p:AndroidSigningKeyPass=env:$keyEnv"
    )

    Write-Host ""
    Write-Host "Publishing signed APK (log: $log) ..."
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
            throw "dotnet publish (apk) failed with exit code $code."
        }

        $cutoff = $started.AddMinutes(-1)
        $candidates = @(
            Get-ChildItem -Path $publishDir, $publishRoot -Filter "*-Signed.apk" -File -ErrorAction SilentlyContinue |
                Where-Object { $_.LastWriteTime -ge $cutoff } |
                Sort-Object LastWriteTime -Descending
        )
        if ($candidates.Count -eq 0) {
            $candidates = @(
                Get-ChildItem -Path $publishDir, $publishRoot -Filter "*.apk" -File -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -notmatch "idsig" -and $_.LastWriteTime -ge $cutoff } |
                    Sort-Object LastWriteTime -Descending
            )
        }
        if ($candidates.Count -eq 0) {
            Write-LogTail -LogPath $log
            throw "dotnet publish (apk) exited 0 but no new .apk was found under $publishDir (newer than $cutoff)."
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

try {
    $apk = Invoke-SignedPublishApk
    if ($null -eq $apk -or $apk -isnot [System.IO.FileInfo] -or [string]::IsNullOrWhiteSpace($apk.FullName)) {
        throw "Publish did not return an APK file object. Not copying."
    }
    if (-not (Test-Path -LiteralPath $apk.FullName)) {
        throw "Publish reported APK at $($apk.FullName) but the file is missing. Not copying."
    }
    Copy-Item -LiteralPath $apk.FullName -Destination $destApk -Force
}
finally {
    Remove-Item -Path "Env:$storeEnv" -ErrorAction SilentlyContinue
    Remove-Item -Path "Env:$keyEnv" -ErrorAction SilentlyContinue
}

$item = Get-Item -LiteralPath $destApk
$hash = (Get-FileHash -LiteralPath $destApk -Algorithm SHA256).Hash
Write-Host ""
Write-Host "Signed APK ready."
Write-Host "  path  : $($item.FullName)"
Write-Host "  size  : $($item.Length) bytes"
Write-Host "  SHA256: $hash"
Write-Host "  built : $($item.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')) Asia/Dhaka"
