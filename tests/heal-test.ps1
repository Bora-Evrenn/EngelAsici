$out = Join-Path $env:TEMP 'heal-test.txt'
$lines = New-Object System.Collections.ArrayList

# 1) DNS'i bilerek "olu" hale getir (127.0.0.1, dinleyen yok)
Set-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -ServerAddresses @('127.0.0.1') -ErrorAction SilentlyContinue
ipconfig /flushdns | Out-Null
Start-Sleep -Seconds 1
[void]$lines.Add("1) Bozulmus DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("   internet (olmali 000): " + (& curl.exe -s -o NUL -m 8 -w "%{http_code}" https://www.google.com/))

# 2) Uygulamayi ac (acilista onarmali)
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 12

[void]$lines.Add("2) Uygulama sonrasi DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("   internet: " + (& curl.exe -s -o NUL -m 10 -w "%{http_code}" https://www.google.com/))
[void]$lines.Add("   speedtest.net: " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://www.speedtest.net/))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
