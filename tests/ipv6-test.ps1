# IPv6 loopback yedegi testi (orphan portlar varken) - yonetici olarak calistir
$out = Join-Path $env:TEMP 'ipv6-test.txt'
$lines = New-Object System.Collections.ArrayList

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WQ {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

function Find-Button([IntPtr]$parent, [string]$needle) {
    $script:found = [IntPtr]::Zero
    $cb = [WQ+EnumProc]{
        param($h, $l)
        $cls = New-Object System.Text.StringBuilder 256
        [void][WQ]::GetClassName($h, $cls, 256)
        if ($cls.ToString().ToUpper().Contains('BUTTON')) {
            $sb = New-Object System.Text.StringBuilder 256
            [void][WQ]::GetWindowText($h, $sb, 256)
            $t = $sb.ToString()
            if ($t.Length -gt 0 -and $t.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $script:found = $h; return $false }
        }
        return $true
    }
    [void][WQ]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

[void]$lines.Add("ONCE 127.0.0.1 portlari: " + ((foreach ($pt in 53,80,443) { $l = Get-NetTCPConnection -LocalPort $pt -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalAddress -eq '127.0.0.1' }; "$pt=$([bool]$l)" }) -join ' '))

$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { 'GUI KAPANDI' | Set-Content $out; exit 1 }

$btn = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn -ne [IntPtr]::Zero) { [void][WQ]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) }
Start-Sleep -Seconds 26

[void]$lines.Add("SONRA sistem DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("Dinleyenler: " + ((Get-NetTCPConnection -LocalPort 53,80,443,8899,8900 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { $_.LocalAddress + ':' + $_.LocalPort }) -join ' '))
[void]$lines.Add("LOG: " + ((Select-String -Path "$env:APPDATA\EngelAsici\engelasici.log" -Pattern 'adresi kullanılacak|GENEL MOD ETKİN' | Select-Object -Last 2 | ForEach-Object { $_.Line }) -join ' || '))

[void]$lines.Add("http  steamstatic : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" http://cdn.akamai.steamstatic.com/))
[void]$lines.Add("https steamstatic : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://cdn.akamai.steamstatic.com/))
[void]$lines.Add("https discord     : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://discord.com/))
[void]$lines.Add("https google      : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://www.google.com/))

$btn2 = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn2 -ne [IntPtr]::Zero) {
    [void][WQ]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 12
}
[void]$lines.Add("KAPAT sonrasi DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("KAPAT sonrasi google: " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://www.google.com/))

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
