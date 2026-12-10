# EngelAsici - Discord UYGULAMASI ile uctan uca test (yonetici)
$out = Join-Path $env:TEMP 'discord-app-test.txt'
$lines = New-Object System.Collections.ArrayList

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WA {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

function Find-Button([IntPtr]$parent, [string]$needle) {
    $script:found = [IntPtr]::Zero
    $cb = [WA+EnumProc]{
        param($h, $l)
        $cls = New-Object System.Text.StringBuilder 256
        [void][WA]::GetClassName($h, $cls, 256)
        if ($cls.ToString().ToUpper().Contains('BUTTON')) {
            $sb = New-Object System.Text.StringBuilder 256
            [void][WA]::GetWindowText($h, $sb, 256)
            $t = $sb.ToString()
            if ($t.Length -gt 0 -and $t.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $script:found = $h; return $false
            }
        }
        return $true
    }
    [void][WA]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

# 1) Discord'u ac (kullanici gibi, koruma KAPALI iken)
$discord = "$env:LOCALAPPDATA\Discord\app-1.0.9271\Discord.exe"
if (Test-Path $discord) {
    if (-not (Get-Process -Name Discord -ErrorAction SilentlyContinue)) {
        Start-Process -FilePath $discord -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 10
    }
}
[void]$lines.Add("1) Discord surec (once): " + (@(Get-Process -Name Discord -ErrorAction SilentlyContinue).Count))
$cmd0 = Get-CimInstance Win32_Process -Filter "Name='Discord.exe'" | Select-Object -First 1 -ExpandProperty CommandLine
[void]$lines.Add("   komut satiri (once): " + $cmd0)

# 2) Arayuzu ac ve korumayi baslat
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { 'GUI KAPANDI' | Set-Content $out -Encoding UTF8; exit 1 }

$btn = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn -ne [IntPtr]::Zero) {
    [void][WA]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    [void]$lines.Add("2) Koruma dugmesine tiklandi")
} else {
    [void]$lines.Add("2) DUGME BULUNAMADI")
}

Start-Sleep -Seconds 28

# 3) Sonuclar
[void]$lines.Add("3) DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("   443/53/8899 dinliyor: " +
    [bool](Get-NetTCPConnection -LocalPort 443 -State Listen -ErrorAction SilentlyContinue) + "/" +
    [bool](Get-NetTCPConnection -LocalPort 53 -State Listen -ErrorAction SilentlyContinue) + "/" +
    [bool](Get-NetTCPConnection -LocalPort 8899 -State Listen -ErrorAction SilentlyContinue))

$discordProcs = Get-CimInstance Win32_Process -Filter "Name='Discord.exe'"
[void]$lines.Add("4) Discord surec (sonra): " + @($discordProcs).Count)
foreach ($dp in $discordProcs) {
    if ($dp.CommandLine -and $dp.CommandLine.Contains('proxy-server')) {
        [void]$lines.Add("   PROXY ILE BASLATILDI: " + $dp.CommandLine)
        break
    }
}

# Discord -> 127.0.0.1:8899 baglantisi var mi?
$proxyConns = 0
foreach ($dp in $discordProcs) {
    $c = Get-NetTCPConnection -OwningProcess $dp.ProcessId -ErrorAction SilentlyContinue |
         Where-Object { $_.RemotePort -eq 8899 }
    $proxyConns += @($c).Count
}
[void]$lines.Add("5) Discord -> 127.0.0.1:8899 baglanti sayisi: " + $proxyConns)

[void]$lines.Add("6) curl discord.com        : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://discord.com/))
[void]$lines.Add("   curl gateway.discord.gg : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://gateway.discord.gg/))
[void]$lines.Add("   curl proxy->gateway     : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" --proxy http://127.0.0.1:8899 https://gateway.discord.gg/))

# 4) Kapat ve temizle
$btn2 = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn2 -ne [IntPtr]::Zero) {
    [void][WA]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 10
}
[void]$lines.Add("7) Kapat sonrasi DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
