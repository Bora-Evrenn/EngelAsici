$out = Join-Path $env:TEMP 'startup-test.txt'
$lines = New-Object System.Collections.ArrayList

# Önce açık pencereleri kapat (yönetici olarak çalışıyoruz)
Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $exe -PassThru
$found = $null
for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 250
    $proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if ($proc -and $proc.MainWindowHandle -ne 0) { $found = $proc; break }
}
$sw.Stop()

if ($found) {
    [void]$lines.Add("Pencere acilis suresi: " + [math]::Round($sw.Elapsed.TotalSeconds, 2) + " sn")
} else {
    [void]$lines.Add("PENCERE ACILMADI (20 sn)")
}

Start-Sleep -Seconds 8
[void]$lines.Add("Bakim sonrasi DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("Portlar: " + ((foreach ($pt in 53,80,443,8899) { $l = Get-NetTCPConnection -LocalPort $pt -State Listen -ErrorAction SilentlyContinue; "$pt=$([bool]$l)" }) -join ' '))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
