# Arayuz dugme testi: Win32 BM_CLICK ile "Korumayi Ac/Kapat"
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class W32C {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@

$regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'

function Find-Button([IntPtr]$parent, [string]$prefix) {
    $script:found = [IntPtr]::Zero
    $cb = [W32C+EnumProc]{
        param($h, $l)
        $sb = New-Object System.Text.StringBuilder 256
        [void][W32C]::GetWindowText($h, $sb, 256)
        if ($sb.ToString().StartsWith($prefix)) { $script:found = $h; return $false }
        return $true
    }
    [void][W32C]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 5

$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { Write-Output 'GUI KAPANDI'; exit 1 }

Write-Output ("ONCE    : ProxyEnable=" + (Get-ItemProperty $regPath).ProxyEnable)

$btn = Find-Button $proc.MainWindowHandle 'Korumayı Aç'
if ($btn -eq [IntPtr]::Zero) { Write-Output 'AC DUGMESI BULUNAMADI'; Stop-Process -Id $p.Id -Force; exit 1 }
[void][W32C]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)   # BM_CLICK
Start-Sleep -Seconds 10

$after = Get-ItemProperty $regPath
Write-Output ("ACILDI  : ProxyEnable=" + $after.ProxyEnable + "  ProxyServer=" + $after.ProxyServer)

$btn2 = Find-Button $proc.MainWindowHandle 'Korumayı Kapat'
if ($btn2 -eq [IntPtr]::Zero) {
    Write-Output 'KAPAT DUGMESI YOK (durum guncellenmedi)'
} else {
    [void][W32C]::SendMessage($btn2, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 6
    Write-Output ("KAPANDI : ProxyEnable=" + (Get-ItemProperty $regPath).ProxyEnable)
}

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Write-Output 'BITTI'

