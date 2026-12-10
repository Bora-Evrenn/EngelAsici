# Discord blokaji teshisi: IP blokaji mi, SNI blokaji mi?
Write-Host '=== 1) Discord IP 443 erisimi ==='
$t = Test-NetConnection -ComputerName 162.159.136.232 -Port 443 -WarningAction SilentlyContinue
Write-Host ("   TcpTestSucceeded: " + $t.TcpTestSucceeded)

Write-Host '=== 2) dogrudan IP (DPI atlatma YOK, SNI=discord.com) ==='
curl.exe -s -o NUL -w "   direct-ip : code=%{http_code} time=%{time_total}`n" --resolve discord.com:443:162.159.136.232 https://discord.com/ -m 8

Write-Host '=== 3) tunel uzerinden (genel mod aktif) ==='
curl.exe -s -o NUL -w "   tunnel    : code=%{http_code} time=%{time_total}`n" https://discord.com/ -m 8

Write-Host '=== 4) diger Discord alan adlari ==='
foreach ($h in @('gateway.discord.gg','cdn.discordapp.com')) {
    curl.exe -s -o NUL -w "   $h : code=%{http_code} time=%{time_total}`n" ("https://" + $h + "/") -m 8
}

Write-Host '=== 5) bilinen calisan siteler (kontrol) ==='
foreach ($h in @('www.google.com','example.com')) {
    curl.exe -s -o NUL -w "   $h : code=%{http_code} time=%{time_total}`n" ("https://" + $h + "/") -m 8
}
