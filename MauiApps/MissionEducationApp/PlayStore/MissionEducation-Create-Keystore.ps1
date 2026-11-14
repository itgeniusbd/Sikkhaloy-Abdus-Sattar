# Create the Mission Education Family Play upload keystore.
# keytool will ask for a password twice. Type it yourself. This script never stores or prints it.
# Run (PowerShell):
#   powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Users\A.SATTAR-PC\Downloads\MissionEducation-Create-Keystore.ps1"

$ErrorActionPreference = "Stop"
$keytool = "C:\Program Files (x86)\Android\openjdk\jdk-17.0.14\bin\keytool.exe"
$dir = "F:\Keystores\MissionEducationApp"
$keystore = Join-Path $dir "missioneducation-upload.keystore"
$alias = "missioneducation"

if (-not (Test-Path -LiteralPath $keytool)) {
    throw "keytool not found at $keytool"
}

New-Item -ItemType Directory -Force -Path $dir | Out-Null

if (Test-Path -LiteralPath $keystore) {
    Write-Host "Keystore already exists:"
    Write-Host "  $keystore"
    Write-Host "No new file was created."
    exit 0
}

Write-Host "Creating PKCS12 upload keystore..."
Write-Host "  file   : $keystore"
Write-Host "  alias  : $alias"
Write-Host "  dname  : CN=Mission Education Family"
Write-Host "keytool will now ask for a password. Type it yourself; it will not appear on screen."

& $keytool -genkeypair -alias $alias -keyalg RSA -keysize 2048 -validity 10000 -storetype PKCS12 -dname "CN=Mission Education Family" -keystore $keystore
if ($LASTEXITCODE -ne 0) { throw "keytool failed with exit $LASTEXITCODE" }

Write-Host "Keystore created."
Write-Host "Write the password down and keep this file safe. Play updates must use the same key."
