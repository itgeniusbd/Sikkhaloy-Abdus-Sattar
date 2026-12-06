# AL-FOUAD Play Store AAB (versionName 1.2.5, versionCode 8).
# Prompts for the upload-keystore password; never writes it to a file, the command line, or the transcript.
# Run (PowerShell):
#   powershell -NoProfile -ExecutionPolicy Bypass -File "F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp\PlayStore\Build-AAB.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$project = "F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp\AlFouadApp.csproj"
$keystore = "F:\Keystores\AlFouadApp\alfouad-upload.keystore"
$alias = "alfouad"
$versionName = "1.2.5"
$dest = "F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp\Output\AlFouad-v$versionName-play.aab"
$storeEnv = "ALFOUAD_UPLOAD_STORE_PASS"
$keyEnv = "ALFOUAD_UPLOAD_KEY_PASS"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}
if (-not (Test-Path -LiteralPath $keystore)) {
    throw "Upload keystore not found: $keystore"
}

Write-Host "AL-FOUAD Play AAB"
Write-Host "  project : $project"
Write-Host "  keystore: $keystore"
Write-Host "  alias   : $alias"
Write-Host "  output  : $dest"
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

$publishDir = "F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp\bin\Release\net10.0-android\publish"
$started = Get-Date
try {
    Push-Location (Split-Path -Parent $project)
    & dotnet publish $project `
        -c Release `
        -f net10.0-android `
        -p:AndroidPackageFormat=aab `
        -p:AndroidKeyStore=true `
        -p:AndroidSigningKeyStore=$keystore `
        -p:AndroidSigningKeyAlias=$alias `
        -p:AndroidSigningStorePass=env:$storeEnv `
        -p:AndroidSigningKeyPass=env:$keyEnv
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
    Remove-Item -Path "Env:$storeEnv" -ErrorAction SilentlyContinue
    Remove-Item -Path "Env:$keyEnv" -ErrorAction SilentlyContinue
}

$signed = Get-ChildItem -Path $publishDir, (Split-Path $publishDir) -Filter "*-Signed.aab" -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $signed) {
    $signed = Get-ChildItem -Path $publishDir, (Split-Path $publishDir) -Filter "*.aab" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}
if (-not $signed) {
    throw "Publish finished but no .aab was found under $publishDir"
}
if ($signed.LastWriteTime -lt $started.AddMinutes(-1)) {
    throw "Found $($signed.FullName) but it is older than this run. Not copying a stale AAB."
}

Copy-Item -LiteralPath $signed.FullName -Destination $dest -Force
$item = Get-Item -LiteralPath $dest
$hash = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
Write-Host ""
Write-Host "Signed AAB ready."
Write-Host "  path  : $($item.FullName)"
Write-Host "  size  : $($item.Length) bytes"
Write-Host "  SHA256: $hash"
Write-Host "  built : $($item.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')) Asia/Dhaka"
