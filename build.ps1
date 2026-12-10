# EngelAsici - derleme betiği (.NET Framework / csc.exe)
# Kullanım: powershell -ExecutionPolicy Bypass -File .\build.ps1

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "src"
$out  = Join-Path $root "build"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) {
    throw "csc.exe bulunamadı. .NET Framework 4.x kurulu olmalı."
}

New-Item -ItemType Directory -Force -Path $out | Out-Null

$sources = Get-ChildItem -Path $src -Filter *.cs | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) { throw "Kaynak dosya bulunamadı: $src" }

$refs = @(
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll"
)

$common = @(
    "/nologo",
    "/optimize+",
    "/platform:anycpu",
    "/codepage:65001",
    "/warn:4",
    "/nowarn:1591"
)

# Simge (opsiyonel): src\app.ico varsa exe'ye gömülür
$iconFile = Join-Path $src "app.ico"
if (Test-Path $iconFile) {
    $common += "/win32icon:$iconFile"
    Write-Host "Simge kullanılıyor: src\app.ico" -ForegroundColor Cyan
}

# Kilitli (çalışan) bir exe varsa derleme öncesi yanına taşı.
function Clear-LockedOutput([string]$path) {
    if (-not (Test-Path $path)) { return }
    try {
        $fs = [System.IO.File]::Open($path, 'Open', 'ReadWrite', 'None')
        $fs.Close()
    } catch {
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
        $newName = [System.IO.Path]::Combine(
            [System.IO.Path]::GetDirectoryName($path),
            [System.IO.Path]::GetFileNameWithoutExtension($path) + ".eski-" + $stamp + ".exe")
        try {
            Move-Item -LiteralPath $path -Destination $newName -Force -ErrorAction Stop
            Write-Host "  (kilitli dosya yana taşındı: $(Split-Path $newName -Leaf))" -ForegroundColor Yellow
        } catch {
            throw "Çıktı dosyası kilitli ve taşınamadı: $path. Çalışan EngelAsici penceresini kapatın."
        }
    }
}

Write-Host "Kaynak dosya sayısı: $($sources.Count)" -ForegroundColor Cyan

Write-Host "GUI derleniyor (EngelAsici.exe) ..." -ForegroundColor Cyan
Clear-LockedOutput (Join-Path $out "EngelAsici.exe")

# GUI her zaman yönetici olarak açılsın (manifest: requireAdministrator)
$manifest = Join-Path $src "app.manifest"
$guiExtra = @()
if (Test-Path $manifest) {
    $guiExtra += "/win32manifest:$manifest"
    Write-Host "Manifest kullanılıyor: src\app.manifest (her zaman yönetici)" -ForegroundColor Cyan
}

$guiOut = & $csc @common @guiExtra "/target:winexe" "/out:$out\EngelAsici.exe" @refs @sources 2>&1
if ($LASTEXITCODE -ne 0) {
    $guiOut | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    throw "GUI derlemesi başarısız (kod $LASTEXITCODE)"
}
if ($guiOut) { $guiOut | ForEach-Object { Write-Host $_ -ForegroundColor Yellow } }

Write-Host "Konsol derleniyor (EngelAsici-cli.exe) ..." -ForegroundColor Cyan
Clear-LockedOutput (Join-Path $out "EngelAsici-cli.exe")
$cliOut = & $csc @common "/target:exe" "/out:$out\EngelAsici-cli.exe" @refs @sources 2>&1
if ($LASTEXITCODE -ne 0) {
    $cliOut | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    throw "CLI derlemesi başarısız (kod $LASTEXITCODE)"
}
if ($cliOut) { $cliOut | ForEach-Object { Write-Host $_ -ForegroundColor Yellow } }

# Yana taşınmış eski exe'ler birikmesin: en yeni 3 tanesi dışındakileri sil
# (hâlâ çalışan/kilitli olanlar silinemez, atlanır).
$old = @(Get-ChildItem $out -Filter "*.eski-*.exe" | Sort-Object LastWriteTime -Descending)
if ($old.Count -gt 3) {
    $removed = 0
    foreach ($f in $old[3..($old.Count - 1)]) {
        try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop; $removed++ } catch { }
    }
    if ($removed -gt 0) { Write-Host "Eski sürüm temizliği: $removed dosya silindi." -ForegroundColor DarkGray }
}

Write-Host ""
Write-Host "Derleme tamamlandı:" -ForegroundColor Green
if (Test-Path $iconFile) { Copy-Item $iconFile (Join-Path $out "app.ico") -Force }
Get-ChildItem $out -Filter *.exe | Select-Object Name, @{n="Boyut (KB)";e={[math]::Round($_.Length/1KB,1)}}, LastWriteTime | Format-Table -AutoSize
