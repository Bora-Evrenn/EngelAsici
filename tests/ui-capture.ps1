# Arayuz ekran goruntusu - koyu tema, iki bolum (BM_CLICK ile gecis)
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class W32 {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public static readonly IntPtr NOTOPMOST = new IntPtr(-2);
}
'@

function Capture([string]$path) {
    $bmp = New-Object Drawing.Bitmap(1200, 900)
    $gfx = [Drawing.Graphics]::FromImage($bmp)
    $gfx.CopyFromScreen(0, 0, 0, 0, $bmp.Size)
    $bmp.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    $gfx.Dispose(); $bmp.Dispose()
    Write-Output ("alindi: " + $path)
}

function Find-Button([IntPtr]$parent, [string]$text) {
    $script:found = [IntPtr]::Zero
    $cb = [W32+EnumProc]{
        param($h, $l)
        $sb = New-Object System.Text.StringBuilder 256
        [void][W32]::GetWindowText($h, $sb, 256)
        if ($sb.ToString() -eq $text) { $script:found = $h; return $false }
        return $true
    }
    [void][W32]::EnumChildWindows($parent, $cb, [IntPtr]::Zero)
    return $script:found
}

$exe = 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 5

$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if (-not $proc) { Write-Output 'GUI KAPANDI'; exit 1 }
$h = $proc.MainWindowHandle

[void][W32]::ShowWindow($h, 9)
[void][W32]::MoveWindow($h, 10, 10, 780, 600, $true)
[void][W32]::SetWindowPos($h, [W32]::TOPMOST, 0, 0, 0, 0, 3)
Start-Sleep -Milliseconds 1500

Capture (Join-Path $env:TEMP 'ui-koruma.png')

$nav = Find-Button $h 'Gelişmiş'
if ($nav -ne [IntPtr]::Zero) {
    [void][W32]::SendMessage($nav, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 900
    [void][W32]::SetWindowPos($h, [W32]::TOPMOST, 0, 0, 0, 0, 3)
    Capture (Join-Path $env:TEMP 'ui-gelismis.png')
} else {
    Write-Output 'Gelismis dugmesi bulunamadi'
}

[void][W32]::SetWindowPos($h, [W32]::NOTOPMOST, 0, 0, 0, 0, 3)
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Write-Output 'BITTI'



