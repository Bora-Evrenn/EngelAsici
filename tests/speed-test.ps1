# EngelAsici - hiz + kapatma testi (yonetici)
$out = Join-Path $env:TEMP 'speed-test.txt'
$lines = New-Object System.Collections.ArrayList

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WS {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

function Find-Button([IntPtr]$parent, [string]$needle) {
    $script:found = [IntPtr]::Zero
    $cb = [WS+EnumProc]{
        param($h, $l)
        $cls = New-Object System.Text.StringBuilder 256
        [void][WS]::GetClassName($h, $cls, 256)
        if ($cls.ToString().ToUpper().Contains('BUTTON')) {
            $sb = New-Object System.Text.StringBuilder 256
            [void][WS]::GetWindowText($h, $sb, 256)
            $t = $sb.ToString()
            if ($t.Length -gt 0 -and $t.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $script:found = $h; return $false
            }
        }
        return $true
    }
    [void][WS]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

function Speed([string]$label) {
    $r = & curl.exe -s -o NUL -m 40 -w "%{speed_download} %{http_code}" "https://speed.cloudflare.com/__down?bytes=20000000"
    $parts = ($r -split ' ')
    $mbps = 0
    if ($parts.Count -ge 1 -and [double]::TryParse($parts[0], [ref]$null)) { }
    try { $bps = [double]$parts[0]; $mbps = [math]::Round(($bps * 8) / 1MB, 2) } catch { }
    [void]$lines.Add(("{0}: {1} Mbit/sn  (http {2})" -f $label, $mbps, $parts[1]))
}

# --- 1) Koruma KAPALI iken hiz
Speed "KORUMA KAPALI  hiz"

Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { 'GUI KAPANDI' | Set-Content $out; exit 1 }

$btn = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn -ne [IntPtr]::Zero) {
    [void][WS]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    [void]$lines.Add("Koruma acildi")
} else { [void]$lines.Add("DUGME BULUNAMADI") }

Start-Sleep -Seconds 25
[void]$lines.Add("DNS (acik): " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))

# --- 2) Koruma ACIK iken hiz + speedtest erisimi
Speed "KORUMA ACIK   hiz"
[void]$lines.Add("speedtest.net    : " + (& curl.exe -s -o NUL -m 15 -w "%{http_code}" https://www.speedtest.net/))
[void]$lines.Add("fast.com         : " + (& curl.exe -s -o NUL -m 15 -w "%{http_code}" https://fast.com/))
[void]$lines.Add("discord.com      : " + (& curl.exe -s -o NUL -m 15 -w "%{http_code}" https://discord.com/))

# --- 3) Kapat ve internetin geri geldigini dogrula
$btn2 = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn2 -ne [IntPtr]::Zero) {
    [void][WS]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 12
}
[void]$lines.Add("DNS (kapali): " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("KAPAT sonrasi google : " + (& curl.exe -s -o NUL -m 15 -w "%{http_code}" https://www.google.com/))
[void]$lines.Add("KAPAT sonrasi speedtest: " + (& curl.exe -s -o NUL -m 15 -w "%{http_code}" https://www.speedtest.net/))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
