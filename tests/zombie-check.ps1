$out = Join-Path $env:TEMP 'zombie.txt'
$lines = New-Object System.Collections.ArrayList

$pidToCheck = 23904
[void]$lines.Add("=== PID $pidToCheck ===")

try {
    $p = Get-Process -Id $pidToCheck -ErrorAction Stop
    [void]$lines.Add("ProcessName: " + $p.ProcessName)
    [void]$lines.Add("SessionId  : " + $p.SessionId)
    [void]$lines.Add("Baslangic  : " + $p.StartTime)
    try { [void]$lines.Add("Yol        : " + $p.Path) } catch { [void]$lines.Add("Yol        : (erisilemedi)") }
} catch {
    [void]$lines.Add("Get-Process hatasi: " + $_.Exception.Message)
}

# taskkill denemesi
$r = & taskkill.exe /F /PID $pidToCheck 2>&1
[void]$lines.Add("taskkill cikti: " + ($r -join ' | '))
Start-Sleep -Seconds 3

try {
    Get-Process -Id $pidToCheck -ErrorAction Stop | Out-Null
    [void]$lines.Add("SONUC: surec HALA VAR")
} catch {
    [void]$lines.Add("SONUC: surec yok (oldu)")
}

# Portlarin durumu
foreach ($port in 53,443,8899) {
    $l = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
    if ($l) {
        $owner = $l[0].OwningProcess
        $nm = ''
        try { $nm = (Get-Process -Id $owner -ErrorAction Stop).ProcessName } catch { $nm = '(bilinmiyor)' }
        [void]$lines.Add("Port $port : dinleniyor, owner=$owner ($nm)")
    } else {
        [void]$lines.Add("Port $port : BOS")
    }
}

$lines | Set-Content -LiteralPath $out -Encoding UTF8
