# record modu kararlilik testi
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici-cli.exe'
$out = Join-Path $env:TEMP 'recordtest.txt'
$lines = New-Object System.Collections.ArrayList

$p = Start-Process -FilePath $exe -ArgumentList @('--tunnel','--mode','record') -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 2

for ($i = 1; $i -le 4; $i++) {
    $d = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve discord.com:443:127.0.0.1 https://discord.com/ -m 8
    $g = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve gateway.discord.gg:443:127.0.0.1 https://gateway.discord.gg/ -m 8
    $a = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve cdn.discordapp.com:443:127.0.0.1 https://cdn.discordapp.com/ -m 8
    [void]$lines.Add("deneme $i -> discord:$d  gateway:$g  cdn:$a")
}

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
