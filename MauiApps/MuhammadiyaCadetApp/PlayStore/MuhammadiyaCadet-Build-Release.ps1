# MSUCM (Muhammadiya Cadet) signed Release APK + Play AAB (versionName from the .csproj, currently 1.1.6 / versionCode 8).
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

# Read the version the project will actually publish (do not hard-code a stale number).
$csprojText = Get-Content -LiteralPath $project -Raw
if ($csprojText -notmatch '<ApplicationDisplayVersion>([^<]+)</ApplicationDisplayVersion>') {
    throw "Could not read ApplicationDisplayVersion from $project"
}
$versionName = $Matches[1].Trim()
if ($csprojText -notmatch '<ApplicationVersion>([^<]+)</ApplicationVersion>') {
    throw "Could not read ApplicationVersion from $project"
}
$versionCode = $Matches[1].Trim()
if ($csprojText -notmatch '<TargetFrameworks>([^<]*net10\.0-android[^<]*)</TargetFrameworks>') {
    throw "Project is not targeting net10.0-android (needed for 16 KB page-size support). Check $project"
}

$outputDir = Join-Path $projectDir "Output"
$playOutputDir = Join-Path $projectDir "PlayStore\Output"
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
New-Item -ItemType Directory -Force -Path $playOutputDir | Out-Null

Write-Host "MSUCM (Muhammadiya Cadet) Release APK + Play AAB"
Write-Host "  project : $project"
Write-Host "  keystore: $keystore"
Write-Host "  alias   : $alias"
Write-Host "  apk     : $destApk"
Write-Host "  version : $versionName (versionCode $versionCode)"
Write-Host "  target  : net10.0-android (16 KB page size supported by this runtime)"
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

function Get-AndroidJavaHome {
	$jdk = "C:\Program Files (x86)\Android\openjdk\jdk-17.0.14"
	if (Test-Path -LiteralPath (Join-Path $jdk "bin\java.exe")) {
		return $jdk
	}
	return $null
}

function Get-ApkSignerBat {
	$root = Join-Path $env:LOCALAPPDATA "Android\Sdk\build-tools"
	if (-not (Test-Path -LiteralPath $root)) {
		return $null
	}
	$bat = Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
		ForEach-Object { Join-Path $_.FullName "apksigner.bat" } |
		Where-Object { Test-Path -LiteralPath $_ } |
		Sort-Object -Descending |
		Select-Object -First 1
	return $bat
}

function Clear-StaleAndroidPackages {
	param(
		[Parameter(Mandatory = $true)][string]$Root,
		[Parameter(Mandatory = $true)][string[]]$Filters
	)
	if (-not (Test-Path -LiteralPath $Root)) {
		return
	}
	foreach ($filter in $Filters) {
		Get-ChildItem -LiteralPath $Root -Recurse -File -Filter $filter -ErrorAction SilentlyContinue |
			Where-Object { $_.Name -notmatch "idsig" } |
			ForEach-Object {
				try {
					Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop
					Write-Host "Removed stale package: $($_.FullName)"
				}
				catch {
					Write-Host "Could not remove $($_.FullName): $($_.Exception.Message)"
				}
			}
	}
}

function Find-PublishedAndroidPackage {
	param(
		[Parameter(Mandatory = $true)][string]$Root,
		[Parameter(Mandatory = $true)][string]$PreferredFilter,
		[Parameter(Mandatory = $true)][string]$FallbackFilter,
		[Parameter(Mandatory = $true)][datetime]$Started
	)
	if (-not (Test-Path -LiteralPath $Root)) {
		return $null
	}
	$files = @(Get-ChildItem -LiteralPath $Root -Recurse -File -ErrorAction SilentlyContinue |
		Where-Object {
			$_.Name -notmatch "idsig" -and
			($_.Name -like $PreferredFilter -or $_.Name -like $FallbackFilter)
		} | Sort-Object LastWriteTime -Descending)
	if ($files.Count -eq 0) {
		return $null
	}
	$preferred = @($files | Where-Object { $_.Name -like $PreferredFilter })
	$pool = $preferred
	if ($pool.Count -eq 0) {
		$pool = $files
	}
	foreach ($minutes in 1, 30, 180) {
		$cutoff = $Started.AddMinutes(-$minutes)
		$hit = @($pool | Where-Object { $_.LastWriteTime -ge $cutoff })
		if ($hit.Count -gt 0) {
			return $hit[0]
		}
	}
	return $pool[0]
}

function Test-AndroidPackageSignature {
	param([Parameter(Mandatory = $true)][string]$Path)
	if ($Path -notlike "*.apk") {
		return
	}
	$signer = Get-ApkSignerBat
	if ([string]::IsNullOrWhiteSpace($signer)) {
		Write-Host "apksigner not found; skipped signature check for $Path"
		return
	}
	$jdk = Get-AndroidJavaHome
	if ($jdk) {
		$env:JAVA_HOME = $jdk
	}
	$out = & $signer verify --print-certs -- $Path 2>&1 | ForEach-Object { $_.ToString() }
	$code = $LASTEXITCODE
	$cnLines = @($out | Where-Object { $_ -match "Signer #|certificate DN:|Distinguished Name" })
	foreach ($line in $cnLines) {
		Write-Host "  $line"
	}
	$joined = ($out -join " ")
	if ($code -ne 0 -or $joined -match "DOES NOT VERIFY") {
		throw "The package at $Path is not a valid signed APK (apksigner did not verify). Not copying to Output."
	}
}


function Invoke-SignedPublish {
    param([Parameter(Mandatory = $true)][ValidateSet("apk", "aab")][string]$Format)

    $log = Join-Path $env:TEMP ("signed-publish-{0}-{1:yyyyMMdd-HHmmss}.log" -f $Format, (Get-Date))
    $errLog = "$log.err"
    $started = Get-Date
    Clear-StaleAndroidPackages -Root $publishRoot -Filters @("*-Signed.apk", "*.apk", "*-Signed.aab", "*.aab")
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
        $fallback = if ($Format -eq "apk") { "*.apk" } else { "*.aab" }
        $signed = Find-PublishedAndroidPackage -Root $publishRoot -PreferredFilter $filter -FallbackFilter $fallback -Started $started
        if ($null -eq $signed) {
            Write-LogTail -LogPath $log
            throw "dotnet publish ($Format) exited 0 but no .$Format was found under $publishRoot."
        }
        if ($Format -eq "apk") {
            Test-AndroidPackageSignature -Path $signed.FullName
        }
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


function Test-16KbPageAlignment {
    param([Parameter(Mandatory = $true)][string]$ApkPath)
    $sdk = $env:ANDROID_HOME
    if ([string]::IsNullOrWhiteSpace($sdk)) {
        $sdk = Join-Path $env:LOCALAPPDATA "Android\Sdk"
    }
    $zipalign = $null
    if (Test-Path -LiteralPath $sdk) {
        $zipalign = Get-ChildItem -LiteralPath (Join-Path $sdk "build-tools") -Filter "zipalign.exe" -Recurse -ErrorAction SilentlyContinue |
            Sort-Object { $_.Directory.Name } -Descending |
            Select-Object -First 1
    }
    if ($null -eq $zipalign) {
        Write-Host "NOTE: zipalign.exe not found; skipped 16 KB page-alignment check."
        Write-Host "      After upload, confirm Play Console > App bundle explorer > Memory page size = Supports 16 KB."
        return
    }
    Write-Host ""
    Write-Host "Checking 16 KB page alignment with $($zipalign.FullName) ..."
    & $zipalign.FullName -c -P 16 4 $ApkPath
    $code = $LASTEXITCODE
    if ($code -eq 0) {
        Write-Host "zipalign -c -P 16: Verification successful."
        Write-Host "NOTE: compressed .so files may not be fully checked by zipalign. Confirm in Play Console after upload."
    } else {
        Write-Host "WARNING: zipalign -c -P 16 exited $code. The APK may still be fine if .so files are compressed."
        Write-Host "         Confirm Play Console > App bundle explorer > Memory page size = Supports 16 KB."
    }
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
Test-16KbPageAlignment -ApkPath $destApk
Write-Host ""
Write-Host "Signed AAB ready."
Show-Artifact $destAab

Copy-Item -LiteralPath $destApk -Destination (Join-Path $playOutputDir (Split-Path $destApk -Leaf)) -Force
Copy-Item -LiteralPath $destAab -Destination (Join-Path $playOutputDir (Split-Path $destAab -Leaf)) -Force
Write-Host ""
Write-Host "Also copied to $playOutputDir"
