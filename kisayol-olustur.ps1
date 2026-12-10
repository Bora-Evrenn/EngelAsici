# EngelAsici - masaustu kisayolu olusturma
# Kullanim: powershell -ExecutionPolicy Bypass -File .\kisayol-olustur.ps1

$ErrorActionPreference = "Stop"

$root      = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe       = Join-Path $root "build\EngelAsici.exe"
$workDir   = Join-Path $root "build"
$desktop   = [Environment]::GetFolderPath("Desktop")

if (-not (Test-Path $exe)) {
    throw "EngelAsici.exe bulunamadi. Once .\build.ps1 calistirin."
}
if ([string]::IsNullOrEmpty($desktop) -or -not (Test-Path $desktop)) {
    throw "Masaustu klasoru bulunamadi."
}

$shell = New-Object -ComObject WScript.Shell

# 1) Normal kisayol
$lnkPath = Join-Path $desktop "EngelAsici.lnk"
$lnk = $shell.CreateShortcut($lnkPath)
$lnk.TargetPath       = $exe
$lnk.WorkingDirectory = $workDir
$lnk.IconLocation     = "$exe,0"
$lnk.Description      = "EngelAsici - DPI Atlatma Araci (GoodbyeDPI benzeri)"
$lnk.WindowStyle      = 1
$lnk.Save()
Write-Host "Olusturuldu: $lnkPath" -ForegroundColor Green

# 2) Yonetici olarak calisan kisayol (DNS/DoH + WinHTTP icin)
$adminPath = Join-Path $desktop "EngelAsici (Yonetici).lnk"
$admin = $shell.CreateShortcut($adminPath)
$admin.TargetPath       = $exe
$admin.WorkingDirectory = $workDir
$admin.IconLocation     = "$exe,0"
$admin.Description      = "EngelAsici - yonetici olarak baslat (DNS/DoH, WinHTTP)"
$admin.WindowStyle      = 1
$admin.Save()

# "Yonetici olarak calistir" bayragini ayarla (lnk ikili yapisinda 0x15 ofseti)
$bytes = [System.IO.File]::ReadAllBytes($adminPath)
$bytes[0x15] = $bytes[0x15] -bor 0x20
[System.IO.File]::WriteAllBytes($adminPath, $bytes)
Write-Host "Olusturuldu: $adminPath  (yonetici)" -ForegroundColor Green

Write-Host ""
Write-Host "Masaustu kisayollari hazir." -ForegroundColor Cyan
Get-ChildItem $desktop -Filter "EngelAsici*.lnk" | Select-Object Name, LastWriteTime | Format-Table -AutoSize
