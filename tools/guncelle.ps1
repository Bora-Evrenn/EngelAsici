# EngelAsici - eski surumu kapat, ayarlari geri al, yeni surumu baslat.
# ASCII-only mesajlar (PowerShell 5 kodlama sorunu olmasin).

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host ''
Write-Host '=== 1) Eski EngelAsici kapatiliyor (nazik) ===' -ForegroundColor Cyan
if (Test-Path "$root\build\EngelAsici-cli.exe") {
    & "$root\build\EngelAsici-cli.exe" --stop | Out-Host
}

foreach ($p in (Get-Process EngelAsici,EngelAsici-cli -ErrorAction SilentlyContinue)) {
    Write-Host ("    {0} ({1}) hala acik -> kapatiliyor" -f $p.ProcessName, $p.Id)
    try { $p | Stop-Process -Force } catch { }
}
Start-Sleep -Seconds 2

Write-Host ''
Write-Host '=== 2) DNS / proxy ayarlari geri aliniyor ===' -ForegroundColor Cyan
if (Test-Path "$root\build\EngelAsici-cli.exe") {
    & "$root\build\EngelAsici-cli.exe" --restore | Out-Host
}

$v4 = (Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.ServerAddresses -contains '127.0.0.1' -or $_.ServerAddresses -contains '127.0.0.2' })
if ($v4) {
    Write-Host '    DNS hala loopback: DHCP ye sifirlaniyor...'
    Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object {
        try { Set-DnsClientServerAddress -InterfaceAlias $_.Name -ResetServerAddresses -ErrorAction Stop } catch { }
    }
    ipconfig /flushdns | Out-Null
}

Write-Host ("    DNS v4: {0}" -f ((Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceAlias -eq 'Wi-Fi' -or $_.InterfaceAlias -eq 'Ethernet' } |
        ForEach-Object { $_.ServerAddresses }) -join ','))

Write-Host ''
Write-Host '=== 3) Yeni surum baslatiliyor (koruma otomatik acilir) ===' -ForegroundColor Cyan
Start-Process -FilePath "$root\build\EngelAsici.exe" -ArgumentList '--auto'
Start-Sleep -Seconds 10

Write-Host ''
Write-Host 'HAZIR: Yeni EngelAsici acildi ve koruma otomatik basladi.' -ForegroundColor Green
Write-Host '       Discord proxy ile yeniden baslar; bir iki dakika icinde baglanir.'
Write-Host ''
Read-Host 'Kapatmak icin Enter'
