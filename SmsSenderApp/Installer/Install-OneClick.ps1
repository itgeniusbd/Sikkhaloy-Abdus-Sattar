# Sikkhaloy SMS Sender 1.0.1 — one-click install (not ClickOnce).
# Copies this folder to C:\Sikkhaloy\SmsSenderApp, makes Desktop + Startup shortcuts, starts the app.
$ErrorActionPreference = "Stop"

$version = "1.0.1"
$source = $PSScriptRoot
$target = "C:\Sikkhaloy\SmsSenderApp"
$exeName = "SmsSenderApp.exe"

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
if (-not (Test-Admin)) {
    Write-Host "PowerShell Run as administrator করে Install.cmd চালান।" -ForegroundColor Red
    exit 1
}

Write-Host "Sikkhaloy SMS Sender $version ইনস্টল" -ForegroundColor Cyan

Get-Process -Name "SmsSenderApp" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

if (-not (Test-Path $target)) {
    New-Item -ItemType Directory -Path $target -Force | Out-Null
}

Write-Host "কপি হচ্ছে: $target" -ForegroundColor Yellow
& robocopy $source $target /E /XD Log /XF Install.ps1 Install.cmd *.pdb *.vshost.* /NFL /NDL /NJH /NJS /NC /NS | Out-Null
if ($LASTEXITCODE -ge 8) {
    throw "কপি হয়নি (robocopy $LASTEXITCODE)।"
}

$logDir = Join-Path $target "Log"
if (-not (Test-Path $logDir)) {
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null
}

$exe = Join-Path $target $exeName
if (-not (Test-Path $exe)) {
    throw "SmsSenderApp.exe পাওয়া যায়নি: $exe"
}

$icon = Join-Path $target "Resources\Sikkhaloy.ico"
$shell = New-Object -ComObject WScript.Shell

function New-AppShortcut([string]$path) {
    $dir = Split-Path -Parent $path
    if (-not (Test-Path $dir)) { return }
    $sc = $shell.CreateShortcut($path)
    $sc.TargetPath = $exe
    $sc.WorkingDirectory = $target
    $sc.Description = "Sikkhaloy SMS Sender $version"
    if (Test-Path $icon) { $sc.IconLocation = $icon } else { $sc.IconLocation = "$exe,0" }
    $sc.Save()
    Write-Host "শর্টকাট: $path" -ForegroundColor Green
}

New-AppShortcut (Join-Path ([Environment]::GetFolderPath("Desktop")) "Sikkhaloy SMS Sender.lnk")
New-AppShortcut (Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "Sikkhaloy SMS Sender.lnk")
New-AppShortcut (Join-Path ([Environment]::GetFolderPath("Startup")) "SikkhaloySmsSender.lnk")
New-AppShortcut (Join-Path ([Environment]::GetFolderPath("CommonStartup")) "SikkhaloySmsSender.lnk")

# পুরনো ClickOnce শর্টকাট, যাতে সেটা আর না খোলে
Get-ChildItem "C:\Users" -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $old = Join-Path $_.FullName "AppData\Roaming\Microsoft\Windows\Start Menu\Programs\SmsSenderApp"
    if (Test-Path $old) {
        Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "পুরনো Start Menu সরানো: $old" -ForegroundColor Yellow
    }
}

Start-Process -FilePath $exe -WorkingDirectory $target
Write-Host ""
Write-Host "ইনস্টল হয়েছে। অ্যাপ চালু আছে। জানালা বন্ধ করবেন না।" -ForegroundColor Green
Write-Host "ফোল্ডার: $target" -ForegroundColor White
Write-Host "লগ: $target\Log\log.txt  —  Single=Automas, Multiple=Automas" -ForegroundColor White
