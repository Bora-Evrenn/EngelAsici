$out = Join-Path $env:TEMP 'dns-fix.txt'
Add-Type -AssemblyName System.Net.NetworkInformation

$lines = New-Object System.Collections.ArrayList
$aliases = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object { $_.Name })

foreach ($nic in $aliases) {
    $current = (Get-DnsClientServerAddress -InterfaceAlias $nic -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses -join ','
    [void]$lines.Add("$nic -> once: $current")
    if ($current -match '127\.0\.0\.1') {
        try {
            Set-DnsClientServerAddress -InterfaceAlias $nic -ResetServerAddresses -ErrorAction Stop
            [void]$lines.Add("$nic -> DHCP'ye sifirlandi")
        } catch {
            [void]$lines.Add("$nic -> HATA: " + $_.Exception.Message)
        }
    }
    $v6 = (Get-DnsClientServerAddress -InterfaceAlias $nic -AddressFamily IPv6 -ErrorAction SilentlyContinue).ServerAddresses -join ','
    if ($v6 -match '::1') {
        try {
            Set-DnsClientServerAddress -InterfaceAlias $nic -ResetServerAddresses -ErrorAction Stop
            [void]$lines.Add("$nic -> IPv6 da DHCP'ye sifirlandi")
        } catch { }
    }
}

ipconfig /flushdns | Out-Null
Start-Sleep -Seconds 2

foreach ($nic in $aliases) {
    $now = (Get-DnsClientServerAddress -InterfaceAlias $nic -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses -join ','
    [void]$lines.Add("$nic -> sonra: $now")
}

$lines | Set-Content -LiteralPath $out -Encoding UTF8
