# Genel mod canli dogrulama
$out = Join-Path $env:TEMP 'general.txt'
$lines = New-Object System.Collections.ArrayList

$dns = Get-DnsClientServerAddress -AddressFamily IPv4 |
       Where-Object { $_.ServerAddresses.Count -gt 0 } |
       ForEach-Object { $_.InterfaceAlias + '=' + ($_.ServerAddresses -join ',') }
[void]$lines.Add("DNS: " + ($dns -join ' | '))

foreach ($h in @('discord.com','gateway.discord.gg','www.google.com','www.wikipedia.org')) {
    $r = & curl.exe -s -o NUL -w "%{http_code} %{time_total}" ("https://" + $h + "/") -m 10
    [void]$lines.Add(("{0,-22} -> {1}" -f $h, $r))
}

$lines | Set-Content -LiteralPath $out -Encoding UTF8
