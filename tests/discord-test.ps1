# EngelAsici - Discord uctan uca test (yonetici olarak calismali)
$out = Join-Path $env:TEMP 'discord-test.txt'
$lines = New-Object System.Collections.ArrayList

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WT {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

# Yalnizca BUTTON sinifli ve metni eslesen kontrolu bulur (etiketleri atlar)
function Find-Button([IntPtr]$parent, [string]$needle) {
    $script:found = [IntPtr]::Zero
    $cb = [WT+EnumProc]{
        param($h, $l)
        $cls = New-Object System.Text.StringBuilder 256
        [void][WT]::GetClassName($h, $cls, 256)
        if ($cls.ToString().ToUpper().Contains('BUTTON')) {
            $sb = New-Object System.Text.StringBuilder 256
            [void][WT]::GetWindowText($h, $sb, 256)
            $text = $sb.ToString()
            if ($text.Length -gt 0 -and $text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $script:found = $h
                return $false
            }
        }
        return $true
    }
    [void][WT]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

# Onceki test pencerelerini kapat (yoneticiyiz)
Get-Process -Name EngelAsici -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

$regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'

$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { 'GUI KAPANDI' | Set-Content $out -Encoding UTF8; exit 1 }

[void]$lines.Add("GUI PID: " + $p.Id)
[void]$lines.Add("ONCE  DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("ONCE  Discord surec: " + (@(Get-Process -Name Discord -ErrorAction SilentlyContinue).Count))

# "Korumay..." dugmesini bul (hem Ac hem Kapat icin ayni dugme)
$btn = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn -eq [IntPtr]::Zero) {
    [void]$lines.Add('DUGME BULUNAMADI')
} else {
    [void][WT]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    [void]$lines.Add('Koruma dugmesine tiklandi')
}

Start-Sleep -Seconds 25

[void]$lines.Add("SONRA DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
[void]$lines.Add("SONRA ProxyEnable: " + (Get-ItemProperty $regPath).ProxyEnable + " / " + (Get-ItemProperty $regPath).ProxyServer)
[void]$lines.Add("443 dinleyen: " + [bool](Get-NetTCPConnection -LocalPort 443 -State Listen -ErrorAction SilentlyContinue))
[void]$lines.Add("53  dinleyen: " + [bool](Get-NetTCPConnection -LocalPort 53 -State Listen -ErrorAction SilentlyContinue))

$cmd = Get-CimInstance Win32_Process -Filter "Name='Discord.exe'" | Select-Object -First 1 -ExpandProperty CommandLine
[void]$lines.Add("Discord komut satiri: " + $cmd)

[void]$lines.Add("curl discord.com        : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://discord.com/))
[void]$lines.Add("curl gateway.discord.gg : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://gateway.discord.gg/))
[void]$lines.Add("curl google.com         : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" https://www.google.com/))
[void]$lines.Add("curl proxy->gateway     : " + (& curl.exe -s -o NUL -m 12 -w "%{http_code}" --proxy http://127.0.0.1:8899 https://gateway.discord.gg/))

# Kapat
$btn2 = Find-Button $proc.MainWindowHandle 'Korumay'
if ($btn2 -ne [IntPtr]::Zero) {
    [void][WT]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 10
    [void]$lines.Add("KAPAT SONRASI DNS: " + ((Get-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -AddressFamily IPv4).ServerAddresses -join ','))
    [void]$lines.Add("KAPAT SONRASI ProxyEnable: " + (Get-ItemProperty $regPath).ProxyEnable)
}

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$lines | Set-Content -LiteralPath $out -Encoding UTF8
