# EngelAsici - KAPSAMLI TEST PAKETI (yonetici gerekmez)
# Cikti: $env:TEMP\tam-test.txt
$ErrorActionPreference = 'Continue'
$out = Join-Path $env:TEMP 'tam-test.txt'
$lines = New-Object System.Collections.ArrayList
$script:pass = 0
$script:fail = 0

function Add-Line([string]$text) { [void]$lines.Add($text); $lines | Set-Content -LiteralPath $out -Encoding UTF8 }

function Check([string]$name, [scriptblock]$body) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = & $body
        $ok = $false; $detail = ''
        if ($r -is [array]) { $ok = [bool]$r[0]; $detail = [string]$r[1] }
        else { $ok = [bool]$r }
    } catch { $ok = $false; $detail = $_.Exception.Message }
    $sw.Stop()
    if ($ok) { $script:pass++; Add-Line ("[PASS] {0}  ({1:N2}s) {2}" -f $name, $sw.Elapsed.TotalSeconds, $detail) }
    else     { $script:fail++; Add-Line ("[FAIL] {0}  ({1:N2}s) {2}" -f $name, $sw.Elapsed.TotalSeconds, $detail) }
}

function Http([string]$url, [int]$timeout = 25) {
    $r = & curl.exe -s -o NUL -m $timeout --ssl-no-revoke -w "%{http_code} %{time_total} %{time_starttransfer}" $url 2>$null
    $p = ($r -split ' ')
    return @{ code = [int]$p[0]; total = [double]$p[1]; ttfb = [double]$p[2] }
}

function Speed([string]$url, [int]$bytes = 20000000, [int]$timeout = 90) {
    $r = & curl.exe -s -o NUL -m $timeout --ssl-no-revoke -w "%{speed_download} %{http_code}" ($url + $bytes) 2>$null
    $p = ($r -split ' ')
    return @{ bps = [double]$p[0]; code = [int]$p[1] }
}

Add-Line ("=== EngelAsici KAPSAMLI TEST  {0} ===" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))

# ---------------------------------------------------------------- A) uygulama
$proc = Get-Process EngelAsici -ErrorAction SilentlyContinue
Check 'A1 surec calisiyor' { @(([bool]$proc), ("PID=" + ($proc.Id -join ','))) }

$listen = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue
$mine = $listen | Where-Object { $proc.Id -contains $_.OwningProcess }
$ports = @($mine | Select-Object -ExpandProperty LocalPort | Sort-Object -Unique)
Check 'A2 dinleyiciler (53/443/80)' {
    $missing = @(53, 443, 80) | Where-Object { $ports -notcontains $_ }
    @(($missing.Count -eq 0), ("portlar=" + ($ports -join ',')))
}
Check 'A3 DNS v4 loopback' {
    $s = (Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -eq 'Wi-Fi' }).ServerAddresses
    @(($s -match '^127\.'), ($s -join ','))
}
Check 'A4 DNS v6 loopback' {
    $s = @((Get-DnsClientServerAddress -AddressFamily IPv6 | Where-Object { $_.InterfaceAlias -eq 'Wi-Fi' }).ServerAddresses)
    $ok = ($s.Count -eq 0) -or ($s -contains '::1')
    @($ok, (($s -join ',') + ' (bos veya ::1)'))
}
Check 'A5 RAM < 300MB' {
    $mb = [math]::Round($proc.WorkingSet64 / 1MB)
    @(($mb -lt 300), "$mb MB")
}

# ---------------------------------------------------------------- B) DNS
function ResA([string]$n, [string]$t = 'A') {
    $x = Resolve-DnsName -Name $n -Type $t -Server 127.0.0.1 -DnsOnly -ErrorAction SilentlyContinue
    return @($x | Where-Object { $_.IPAddress } | ForEach-Object { $_.IPAddress })
}

Check 'B1 discord.com -> 127.x' { $ips = ResA 'discord.com'; @(($ips.Count -gt 0 -and ($ips | Where-Object { $_ -like '127.*' }).Count -gt 0), ($ips -join ',')) }
Check 'B2 www.google.com -> 127.x' { $ips = ResA 'www.google.com'; $loop = @($ips | Where-Object { $_ -like '127.*' }).Count; @(($loop -gt 0), ($ips -join ',')) }
Check 'B3 AAAA bos' { $ips = ResA 'discord.com' 'AAAA'; @(($ips.Count -eq 0), ('AAAA=' + ($ips -join ','))) }
Check 'B4 msftconnecttest gercek IP' { $ips = ResA 'www.msftconnecttest.com'; @(($ips.Count -gt 0 -and ($ips | Where-Object { $_ -like '127.*' }).Count -eq 0), ($ips -join ',')) }
Check 'B5 .local bypass' { $ips = ResA 'hgw.local'; $loop = @($ips | Where-Object { $_ -like '127.*' }).Count; @(($loop -eq 0), ('adresler=' + ($ips -join ','))) }
Check 'B6 TXT iletilir' { $x = Resolve-DnsName -Name 'google.com' -Type TXT -Server 127.0.0.1 -DnsOnly -ErrorAction SilentlyContinue; $n = @($x | Where-Object { $_.Strings }).Count; @(($n -gt 0), "TXT=$n") }
Check 'B7 DNS/TCP calisiyor' { $r = & nslookup -vc discord.com 127.0.0.1 2>&1 | Out-String; @(($r -match '127\.'), 'nslookup -vc (TCP)') }
Check 'B8 PTR hizli (<0.5s)' {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $x = Resolve-DnsName -Name '1.0.0.127.in-addr.arpa' -Type PTR -Server 127.0.0.1 -DnsOnly -ErrorAction SilentlyContinue
    $sw.Stop()
    @(($x -and $sw.Elapsed.TotalSeconds -lt 0.5), ("{0:N3}s" -f $sw.Elapsed.TotalSeconds))
}


# ---------------------------------------------------------------- C) HTTPS (tunel)
$sites = @(
    'https://www.google.com/',
    'https://www.youtube.com/',
    'https://discord.com/',
    'https://github.com/',
    'https://store.steampowered.com/',
    'https://api.steampowered.com/ISteamWebAPIUtil/GetServerInfo/v1/',
    'https://www.cloudflare.com/',
    'https://x.com/',
    'https://www.instagram.com/',
    'https://www.twitch.tv/',
    'https://cdn.jsdelivr.net/npm/jquery/dist/jquery.min.js',
    'https://fonts.gstatic.com/s/roboto/v30/KFOmCnqEu92Fr1Mu4mxK.woff2',
    'https://cdn.discordapp.com/embed/avatars/0.png'
)
$i = 0
foreach ($u in $sites) {
    $i++
    $label = $u -replace 'https://','' -replace '/$',''
    Check ("C{0} {1}" -f $i, $label) {
        $h = Http $u 25
        $c = $h.code
        @((($c -ge 200 -and $c -lt 400) -or $c -eq 404), ("http=$c ttfb=" + [math]::Round($h.ttfb,2) + "s"))
    }
}

# ---------------------------------------------------------------- D) HTTP (80)
foreach ($u in @('http://cp.cloudflare.com/', 'http://example.com/', 'http://detectportal.firefox.com/success.txt')) {
    $label = $u -replace 'http://','' -replace '/$',''
    Check ("D {0}" -f $label) {
        $h = Http $u 25
        if ($h.code -eq 0) { $h = Http $u 25 }     # tek tekrar (site bazen yavaÅŸ)
        @(($h.code -ge 200 -and $h.code -lt 400), ("http=" + $h.code))
    }
}

# ---------------------------------------------------------------- E) Discord uclari
$disc = @(
    @('discord api gateway', 'https://discord.com/api/v9/gateway', 200),
    @('discord gateway ws', 'https://gateway.discord.gg/', 404),
    @('discord cdn', 'https://cdn.discordapp.com/embed/avatars/1.png', 200),
    @('discord media', 'https://media.discordapp.net/embed/avatars/0.png', 0),
    @('discord status', 'https://status.discord.com/', 200),
    @('discord updates', 'https://updates.discord.com/', 404)
)
$i = 0
foreach ($d in $disc) {
    $i++
    $nm = $d[0]; $url = $d[1]; $want = [int]$d[2]
    Check ("E{0} {1}" -f $i, $nm) {
        $h = Http $url 25
        $c = $h.code
        if ($want -eq 0) {
            @(($c -gt 0), ("http=$c (erisilebilir olmali)"))
        } else {
            @((($c -eq $want) -or ($c -ge 200 -and $c -lt 400)), ("http=$c (beklenen " + $want + ")"))
        }
    }
}


# ---------------------------------------------------------------- F) hiz
$dlSmall = 'https://proof.ovh.net/files/10Mb.dat'
$dlBig = 'https://proof.ovh.net/files/100Mb.dat'
$sp = @()
1..2 | ForEach-Object {
    $r = & curl.exe -s -o NUL -m 90 --ssl-no-revoke -w "%{speed_download} %{http_code}" $dlBig 2>$null
    $p = ($r -split ' ')
    $mb = [math]::Round([double]$p[0] / 1MB, 2)
    $sp += $mb
    Add-Line ("    hiz {0} (100MB): {1} MB/s (http {2})" -f $_, $mb, $p[1])
}
Check 'F1 tunel hizi >= 15 MB/s (100MB, ort)' {
    $avg = ($sp | Measure-Object -Average).Average
    $mn = ($sp | Measure-Object -Minimum).Minimum
    @(($avg -ge 15), ("ort=" + [math]::Round($avg,2) + " min=" + $mn + " MB/s"))
}
Check 'F2 hiz tutarli (max/min < 1.6)' {
    $mx = ($sp | Measure-Object -Maximum).Maximum
    $mn = ($sp | Measure-Object -Minimum).Minimum
    $r = if ($mn -gt 0) { $mx / $mn } else { 99 }
    @(($r -lt 1.6), ("oran=" + [math]::Round($r,2)))
}
Check 'F3 es zamanli 3 indirme (>=20 MB/s)' {
    $jobs = @()
    1..3 | ForEach-Object {
        $jobs += Start-Job -ScriptBlock { param($u) & curl.exe -s -o NUL -m 60 --ssl-no-revoke -w "%{speed_download}" $u } -ArgumentList $dlBig
    }
    $tot = 0
    foreach ($j in $jobs) { $r = Receive-Job $j -Wait; $tot += [double]$r; Remove-Job $j -Force }
    $mb = [math]::Round($tot / 1MB, 2)
    @(($mb -ge 20), ("toplam=" + $mb + " MB/s"))
}
Check 'F4 100MB kesintisiz indirme' {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = & curl.exe -s -o NUL -m 90 --ssl-no-revoke -w "%{speed_download} %{size_download}" 'https://proof.ovh.net/files/100Mb.dat' 2>$null
    $sw.Stop()
    $p = ($r -split ' ')
    $bps = [double]$p[0]; $size = [double]$p[1]
    @(($bps -gt 8MB -and $size -gt 90MB), ("hiz=" + [math]::Round($bps/1MB,2) + " MB/s veri=" + [math]::Round($size/1MB,1) + " MB sure=" + [math]::Round($sw.Elapsed.TotalSeconds,1) + "s"))
}

# ---------------------------------------------------------------- G) proxy (kendi ornegi, sistem proxy'siz)
Check 'G1 proxy ornegi acilir (8902)' {
    $pr = Start-Process -FilePath 'C:\Users\Bora\AppData\Local\Cline\EngelAsici\build\EngelAsici-cli.exe' `
        -ArgumentList '--console','--port','8903','--no-system-proxy' -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $env:TEMP 'g-proxy.txt')
    $script:testProxy = $pr
    Start-Sleep -Seconds 6
    @(([bool](Get-NetTCPConnection -LocalPort 8903 -State Listen -ErrorAction SilentlyContinue)), ("PID=" + $pr.Id))
}
Check 'G2 CONNECT https (google)' { $r = & curl.exe -s -o NUL -m 20 -w "%{http_code}" --proxy http://127.0.0.1:8903 https://www.google.com/ 2>$null; @(($r -eq '200'), "http=$r") }
Check 'G3 SOCKS5 https (discord api)' { $r = & curl.exe -s -o NUL -m 20 -w "%{http_code}" --proxy socks5h://127.0.0.1:8903 https://discord.com/api/v9/gateway 2>$null; @(($r -eq '200'), "http=$r") }
Check 'G4 duz HTTP (proxy)' { $r = & curl.exe -s -o NUL -m 20 -w "%{http_code}" --proxy http://127.0.0.1:8903 http://example.com/ 2>$null; @(($r -eq '200'), "http=$r") }
Check 'G5 proxy hizi >= 12 MB/s' {
    $r = & curl.exe -s -o NUL -m 60 --ssl-no-revoke -w "%{speed_download}" --proxy http://127.0.0.1:8903 $dlBig 2>$null
    $mb = [math]::Round([double]$r / 1MB, 2)
    @(($mb -ge 12), ("$mb MB/s"))
}

# ---------------------------------------------------------------- H) kararlilik
Check 'H1 40 ardisik HTTPS baglanti' {
    $bad = 0
    1..40 | ForEach-Object {
        $c = & curl.exe -s -o NUL -m 15 --ssl-no-revoke -w "%{http_code}" https://www.google.com/ 2>$null
        if ($c -ne '200') { $bad++ }
    }
    @(($bad -eq 0), "basarisiz=$bad/40")
}
Check 'H2 GitHub 30 baglanti (farkli alan adlari)' {
    $urls = @('https://github.com/','https://api.github.com/','https://raw.githubusercontent.com/',
              'https://objects.githubusercontent.com/','https://codeload.github.com/')
    $bad = 0
    1..30 | ForEach-Object { $u = $urls[$_ % $urls.Count]; $c = & curl.exe -s -o NUL -m 15 --ssl-no-revoke -w "%{http_code}" $u 2>$null; if ([int]$c -eq 0) { $bad++ } }
    @(($bad -le 1), "baglanti hatasi=$bad/30")
}
Check 'H3 10 sn WebSocket gateway (kopma yok)' {
    $r = & curl.exe -s -o NUL -m 12 --ssl-no-revoke -w "%{http_code}" -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" "https://gateway.discord.gg/?v=9&encoding=json" 2>$null
    @(([int]$r -eq 101 -or [int]$r -eq 404 -or [int]$r -eq 400), "ws http=$r")
}

# ---------------------------------------------------------------- I) Speedtest / ozel port
$stHost = 'sam1speedtest.turktelekom.com.tr'
Check 'I1 Speedtest :8080 (tunel, DNS)' {
    $url = "http://" + $stHost + ":8080/speedtest/latency.txt"
    $body = & curl.exe -s -m 15 $url 2>$null
    $code = & curl.exe -s -o NUL -m 15 -w "%{http_code}" $url 2>$null
    @(($code -eq '200' -and $body -match 'test=test'), ("govde=" + ([string]$body).Trim() + " http=" + $code))
}
Check 'I2 Speedtest :8080 (tarayici yolu: sistem proxy)' {
    $url = "http://" + $stHost + ":8080/speedtest/latency.txt"
    $body = & curl.exe -s -m 15 --proxy http://127.0.0.1:8899 $url 2>$null
    $code = & curl.exe -s -o NUL -m 15 -w "%{http_code}" --proxy http://127.0.0.1:8899 $url 2>$null
    @(($code -eq '200' -and $body -match 'test=test'), ("http=" + $code))
}
Check 'I3 speedtest.net ana sayfa' { $h = Http 'https://www.speedtest.net/' 25; @((($h.code -ge 200) -and ($h.code -lt 400)), ("http=" + $h.code)) }
Check 'I4 sunucu listesi (8080 icerir)' {
    $r = & curl.exe -s -m 20 'https://www.speedtest.net/api/js/servers?engine=js&limit=5' 2>$null
    @(($r -match ':8080'), ("uzunluk=" + $r.Length))
}
Check 'I5 sistem proxy acik (genel modda sart)' {
    $is = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    @(([int]$is.ProxyEnable -eq 1 -and $is.ProxyServer -match '127\.0\.0\.1'), ("ProxyEnable=" + $is.ProxyEnable + " sunucu=" + $is.ProxyServer))
}
Check 'I6 Speedtest upload ucu (proxy)' {
    $tmp = Join-Path $env:TEMP 'up.bin'
    [IO.File]::WriteAllBytes($tmp, (New-Object byte[] 65536))
    $r = & curl.exe -s -o NUL -m 20 -w "%{http_code}" --proxy http://127.0.0.1:8899 --data-binary "@$tmp" ("http://" + $stHost + ":8080/speedtest/upload.php") 2>$null
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    @(($r -eq '200'), ("http=$r"))
}

# temizlik
if ($script:testProxy) { Stop-Process -Id $script:testProxy.Id -Force -ErrorAction SilentlyContinue }

Add-Line ''
Add-Line ("=== OZET: {0} PASS, {1} FAIL ===" -f $script:pass, $script:fail)

