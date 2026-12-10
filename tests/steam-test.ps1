# EngelAsici - Steam CDN testi (yonetici)
$out = Join-Path $env:TEMP 'steam-test.txt'
$lines = New-Object System.Collections.ArrayList

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WV {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

function Find-Button([IntPtr]$parent, [string]$needle) {
    $script:found = [IntPtr]::Zero
    $cb = [WV+EnumProc]{
        param($h, $l)
        $cls = New-Object System.Text.StringBuilder 256
        [void][WV]::GetClassName($h, $cls, 256)
        if ($cls.ToString().ToUpper().Contains('BUTTON')) {
            $sb = New-Object System.Text.StringBuilder 256
            [void][WV]::GetWindowText($h, $sb, 256)
            $t = $sb.ToString()
            if ($t.Length -gt 0 -and $t.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $script:found = $h; return $false }
        }
        return $true
    }
    [void][WV]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { 'GUI KAPANDI' | Set-Content $out; exit 1 }

$btn = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn -ne [IntPtr]::Zero) { [void][WV]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) }
Start-Sleep -Seconds 25

[void]$lines.Add("DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
foreach ($port in 80,443) {
    $l = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
    [void]$lines.Add("port $port dinleniyor: " + [bool]$l)
}

[void]$lines.Add("http  cdn.akamai.steamstatic.com : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" http://cdn.akamai.steamstatic.com/))
[void]$lines.Add("http  steamcdn-a.akamaihd.net    : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" http://steamcdn-a.akamaihd.net/))
[void]$lines.Add("https cdn.akamai.steamstatic.com : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://cdn.akamai.steamstatic.com/))
[void]$lines.Add("https (revocation kapali)        : " + (& curl.exe --ssl-no-revoke -s -o NUL -m 12 -w "%{http_code}" https://cdn.akamai.steamstatic.com/))
[void]$lines.Add("https steamcommunity.com         : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://steamcommunity.com/))
[void]$lines.Add("https discord.com                : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://discord.com/))
[void]$lines.Add("http  example.com                : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" http://example.com/))

# Kapat
$btn2 = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn2 -ne [IntPtr]::Zero) {
    [void][WV]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 12
}
[void]$lines.Add("KAPAT sonrasi DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("KAPAT sonrasi google: " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://www.google.com/))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
