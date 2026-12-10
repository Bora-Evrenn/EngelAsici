# Tünel modlarının Discord uzerindeki etkisi
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici-cli.exe'
$out = Join-Path $env:TEMP 'modtest.txt'
$lines = New-Object System.Collections.ArrayList

foreach ($mode in @('off','sni','record')) {
    $p = Start-Process -FilePath $exe -ArgumentList @('--tunnel','--mode',$mode) -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    [void]$lines.Add("--- mode=$mode")

    $d = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve discord.com:443:127.0.0.1 https://discord.com/ -m 8
    [void]$lines.Add("   discord.com        : $d")

    $g = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve gateway.discord.gg:443:127.0.0.1 https://gateway.discord.gg/ -m 8
    [void]$lines.Add("   gateway.discord.gg : $g")

    $w = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" --resolve www.google.com:443:127.0.0.1 https://www.google.com/ -m 8
    [void]$lines.Add("   www.google.com     : $w")

    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700
}

$lines | Set-Content -LiteralPath $out -Encoding UTF8
Write-Output "BITTI"
