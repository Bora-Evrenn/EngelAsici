# EngelAsici

**GoodbyeDPI benzeri DPI / SNI engel atlatma aracı — Windows için**

EngelAsici, Deep Packet Inspection (DPI) cihazlarının TLS el sıkışmasındaki **SNI (sunucu adı)**
alanını okuyarak uyguladığı site engellerini aşar. GoodbyeDPI'ın kullandığı tekniğin
(ClientHello'yu TCP seviyesinde parçalama) kullanıcı alanında çalışan bir sürümünü sunar:
kernel sürücüsü **yoktur**, kurulum gerektirmez, sistem dosyalarını değiştirmez.

---

## 1. Ne yapar?

| Özellik | Açıklama |
|---|---|
| TLS ClientHello parçalama | İlk TLS paketini 2–16 parçaya böler; paket bazlı DPI SNI'yı göremez |
| **Siteye göre yöntem** | Çalışan yöntem her site için otomatik bulunur ve hatırlanır; bölünmüş ClientHello'yu reddeden sunucularda (ör. Microsoft oturum açma) parçalama kapanır |
| **İnternet uygulamaya bağlı değildir** | Bağdaştırıcı DNS'i değişmez, sabit proxy yazılmaz; uygulama çökse bile engelsiz siteler çalışır |
| **GENEL MOD** | DNS yönlendirme + şeffaf tünel: **tüm uygulamalar** (Discord, oyunlar) proxy ayarı olmadan |
| 6 farklı yöntem | `sni`, `sni-end`, `header`, `fixed`, `record`, `off` |
| HTTP CONNECT proxy | Tarayıcılar, Discord, Steam, Chromium/Electron uygulamaları |
| SOCKS5 proxy | Telegram ve diğer istemciler (aynı port, otomatik algılama) |
| HTTP Host parçalama | Şifresiz (http://) sitelerde de Host tabanlı engelleri aşar |
| DoH çözümleyici | DNS zehirlenmesinde yedek yol (Cloudflare / Google / Quad9) |
| Sistem proxy otomasyonu | WinINET **PAC** (`PROXY …; DIRECT`) + isteğe bağlı WinHTTP; **otomatik yedek ve geri alma** |
| Sistem DNS/DoH ayarı | `netsh dns add encryption` ile şifreli DNS (yönetici) |
| GUI + konsol | Koyu temalı Türkçe arayüz, canlı günlük, istatistik, bağlantı testi |
| **Orphan port dayanıklılığı** | 127.0.0.1/::1 doluysa otomatik olarak **127.0.0.2…127.0.0.9** adresine ve boş bir proxy portuna geçer — yeniden başlatma gerekmez |
| **DNS zehirlenmesine dayanıklı** | Proxy ve tünelden geçen adlar **DoH ile önce** çözülür (gerçek IP), sistem DNS'i yalnızca yedektir |
| **Her zaman yönetici** | Exe manifest'i `requireAdministrator` — çift tıkla, UAC onayla, tam koruma |
| **Discord otomatik** | Koruma açılırken açık Discord yeniden başlatılır (eski DNS önbelleği temizlensin diye) |
| Uygulama ikonu | Kalkan simgesi exe'ye gömülü (kısayol/görev çubuğu), `tools/MakeIcon.cs` ile yeniden üretilebilir |
| Kendi kendini test | `--selftest` ile 21 entegrasyon testi |

---

## 2. Nasıl çalışır? (teknik özet)

1. Tarayıcı `https://engelli-site.com` adresine giderken proxy'ye `CONNECT engelli-site.com:443` der.
2. EngelAsici hedefe bağlanır ve istemcinin gönderdiği **TLS ClientHello** paketini yakalar.
3. ClientHello içindeki SNI uzantısı ayrıştırılır (`TlsFragmenter.Parse`) ve alan adının
   tam ortası hesaplanır.
4. Paket iki ayrı TCP segmenti olarak, aralarında küçük bir gecikmeyle gönderilir:

   ```
   [ ClientHello ... www.wiki ]  → 25 ms →  [ pedia.org ... ]
   ```

   DPI cihazı ilk segmentte `www.wiki`, ikincisinde `pedia.org` görür; engel listesiyle
   eşleşme oluşmaz. Sunucu tarafında TCP akışı birleştiği için el sıkışma sorunsuz tamamlanır.

5. `record` yönteminde ClientHello iki ayrı **TLS kaydına** bölünür (handshake mesajının
   kayıtlar arasında bölünmesi TLS standardına uygundur). Bazı DPI'lar TCP birleştirme
   yaptığı için bu yöntem daha etkili olabilir.

Doğrulama çıktısı (kendi testlerimizden):

```
plan: SNI ortası @ 75/91 bayt, SNI=www.wikipedia.org, 2 parça
hedefe ulaşan parça sayısı: 2 [75,16]      <-- gerçekten 2 ayrı segment
TLS el sıkışması tamam: Tls  yanıt: HTTP/1.1 200 OK
```

---

## 3. GoodbyeDPI'dan farkı

| | GoodbyeDPI | EngelAsici |
|---|---|---|
| Çalışma seviyesi | WinDivert çekirdek sürücüsü (paket seviyesi) | Kullanıcı alanı proxy (uygulama seviyesi) |
| Kurulum / sürücü imzası | Gerekir (`.sys`) | **Gerekmez** |
| Kapsam | Tüm TCP trafiği (oyunlar dahil) | Proxy kullanan uygulamalar |
| Risk | Sürücü/antivirüs çakışması, BSOD riski | Düşük; tüm ayarlar geri alınabilir |

> **Kapsam notu:** Ham soket kullanan oyunlar ve proxy ayarını yok sayan bazı uygulamalar
> bu araçtan geçmez. Tam sistem geneli paket müdahalesi için GoodbyeDPI/zapret gibi
> sürücü tabanlı çözümler gerekir.

---

## 4. Derleme

Gereksinim: **Windows 8/10/11** + **.NET Framework 4.5+** (Windows ile birlikte gelir).
Harici paket, SDK, NuGet **yok**; derleyici olarak Windows'un kendi `csc.exe`'si kullanılır.

```powershell
cd EngelAsici
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Çıktılar:

```
build\EngelAsici.exe       -> Grafik arayüz (çift tıkla)
build\EngelAsici-cli.exe   -> Konsol sürümü (scriptler için)
```

---

## 5. Kullanım

**Hangi yolu seçmeliyim?**

| İhtiyaç | Yol | Yönetici? |
|---|---|---|
| Discord + oyunlar + tarayıcılar (hepsi) | **Korumayı Aç** (yönetici olarak) → GENEL MOD | Evet |
| Sadece tarayıcılar | **Korumayı Aç** (yöneticisiz) → sistem proxy'si | Hayır |
| DNS tabanlı engel | GENEL MOD (DNS'i de kendisi yönetir) | Evet |

### 5.1 Arayüz (tek düğme)

`baslat.bat` (veya `build\EngelAsici.exe`) çift tıkla → **Korumayı Aç**.

| Bölüm | İçerik |
|---|---|
| **Koruma** sekmesi | Durum kartı, **Korumayı Aç/Kapat**, *Bağlantıyı test et*, *Ayarları geri al*, *Yönetici olarak yeniden başlat* |
| **Gelişmiş** sekmesi | Yöntem (varsayılan **Otomatik**), port, gecikme, parça, sabit konum, ayrıntılı günlük + günlük penceresi |

- **Korumayı Aç**:
  - Yönetici izni varsa → **GENEL MOD** (DNS yönlendirme + şeffaf tünel): *tüm uygulamalar* korunur.
    Açık bir **Discord** varsa otomatik kapatılıp yeniden başlatılır
    (Discord kendi DNS önbelleğini tuttuğu için bu şart).
  - Yönetici izni yoksa → otomatik olarak **sistem proxy'si** moduna düşer (tarayıcılar, Steam) ve kart
    "Koruma açık (sınırlı)" diye uyarır.
- Exe **her zaman yönetici** olarak açılır (`app.manifest` → `requireAdministrator`), yani normalde
  "sınırlı" moda düşmez; UAC onayı yeterli.
- **Korumayı Kapat** → tüm internet ayarları (proxy + DNS) **otomatik** eski hâline döner.
- **Bağlantıyı test et** → Google ve Discord'a gerçek TLS bağlantısı dener, sonucu kartın altında yazar.
- **Ayarları geri al** → bir şey ters giderse her şeyi fabrika ayarına döndürür.
- **Yönetici olarak yeniden başlat** → UAC ile yeniden açar (tüm uygulamalar için gerekli).

### 5.2 Konsol / CLI

```bat
:: Varsayılan: SNI ortası, 2 parça, sistem proxy'si açık
EngelAsici-cli.exe --console

:: Özel ayarlar
EngelAsici-cli.exe --console --port 8899 --mode sni --fragments 2 --delay 25

:: Sadece proxy, sistem ayarlarına dokunmadan
EngelAsici-cli.exe --console --no-system-proxy

:: DoH + WinHTTP (yönetici gerekir)
EngelAsici-cli.exe --console --dns cloudflare --winhttp

:: Ayarları geri al / test et / kapat / otomatik başlat
EngelAsici-cli.exe --restore
EngelAsici-cli.exe --selftest
EngelAsici-cli.exe --stop          :: açık pencereyi kapat + DNS/proxy geri al
EngelAsici-cli.exe --auto          :: açık pencereyi kapat, yeni sürümü aç, korumayı başlat
EngelAsici-cli.exe --ports         :: hangi loopback adresi/port seçileceğini göster
```

| Seçenek | Açıklama |
|---|---|
| `--port N` | Yerel proxy portu (varsayılan `8899`) |
| `--mode M` | `sni`, `sni-end`, `header`, `fixed`, `record`, `off` |
| `--split N` | `fixed` modunda kesme konumu (bayt) |
| `--fragments N` | İlk paket kaç parçaya bölünsün (2–16) |
| `--delay MS` | Parçalar arası bekleme (varsayılan 25 ms) |
| `--dns cloudflare\|google\|quad9\|none` | Sistem DNS'i + DoH |
| `--system-proxy` / `--no-system-proxy` | Sistem proxy'sini ayarla / dokunma |
| `--winhttp` | WinHTTP proxy'sini de ayarla (yönetici) |
| `--no-http` / `--no-socks` | Protokolü kapat |
| `--no-split-http` | HTTP Host parçalamayı kapat |
| `--verbose` | Ayrıntılı günlük (kesme noktaları, DNS kaynağı) |
| `--general` | **GENEL MOD**: DNS yönlendirme + şeffaf tünel (yönetici) |
| `--general-http` | Genel modda 80 portunu da tünelle |
| `--tunnel` | Yalnızca şeffaf tünel (tanılama, DNS değişmez) |

### 5.3 Elle proxy tanımlama (sistem proxy'sine dokunmadan)

| Uygulama | Ayar |
|---|---|
| **Firefox** | Ayarlar → Ağ Ayarları → Manuel → HTTP Proxy `127.0.0.1:8899`, "HTTPS için de kullan" |
| **Chrome / Edge** | Sistem proxy'sini kullanır (araç bunu otomatik ayarlar) |
| **Telegram** | Ayarlar → Gelişmiş → Bağlantı türü → SOCKS5 → `127.0.0.1` port `8899` |
| **curl** | `curl --proxy http://127.0.0.1:8899 https://www.google.com` |
| **Git** | `git config --global http.proxy http://127.0.0.1:8899` |

### 5.4 Discord (özel durum: sistem proxy'sini yok sayar)

Discord masaüstü uygulaması Chromium tabanlı olmasına rağmen Windows sistem proxy'sini
çoğu sürümde **kullanmaz**. Proxy adresini doğrudan parametre olarak alması gerekir.

**Arayüzden (en kolay):** `Başlat` → **"Discord'u proxy ile başlat"**
→ açık Discord kapatılır ve `--proxy-server=http://127.0.0.1:8899` ile yeniden açılır.

**Konsoldan:**

```bat
:: 1. terminal: proxy'yi başlat
EngelAsici-cli.exe --console

:: 2. terminal: Discord'u proxy ile aç (açık Discord'u kapatıp yeniden başlatır)
EngelAsici-cli.exe --discord

:: veya tek tıkla: proxy kapalıysa arka planda başlatır, sonra Discord'u açar
discord-proxy.bat
```

**Elle (Discord tamamen kapalıyken):**

```bat
"%LOCALAPPDATA%\Discord\app-1.0.XXXX\Discord.exe" --proxy-server=http://127.0.0.1:8899
```

> **Önemli notlar**
> - Parametreler yalnızca **ilk açılışta** okunur; Discord açıkken çalıştırırsanız otomatik
>   kapatılıp yeniden başlatılır (EngelAsici bunu yapar).
> - **Sesli sohbet çalışmaz:** Discord sesi UDP/WebRTC kullanır, HTTP/SOCKS proxy UDP taşımaz.
>   Yazılı kanallar, sunucu ve arkadaş listesi çalışır; ses için VPN veya TURN proxy gerekir.
> - Microsoft Store sürümü komut satırı parametresi kabul etmez (sistem proxy'si denenmeli).
> - Discord'u güncelleme sonrası yeniden başlatırsanız parametre kaybolur; düğmeyi tekrar kullanın.

### 5.5 GENEL MOD — tüm uygulamalar (Discord, oyunlar, mağaza uygulamaları)

Proxy ayarı yapılamayan uygulamalar için **asıl genel çözüm** budur: engelli alan adları için
DNS yönlendirme kuralı (Windows NRPT) + şeffaf SNI tüneli. Sürücü gerekmez, MITM yapılmaz.

**Nasıl kullanılır (arayüz):**

1. `genel-mod-yonetici.bat` veya `baslat-yonetici.bat` (yönetici şart — DNS yönlendirme kuralı eklenir)
2. **Korumayı Aç** düğmesine bas (kart "Koruma açık" olur)
3. Discord'u/game'i normal şekilde aç (özel launcher gerekmez)

**Konsoldan:** `EngelAsici-cli.exe --general` (yönetici terminal)

**Nasıl çalışır?**

```
engelli ad --NRPT--> 127.0.0.1:53 (EngelAsici)       "discord.com = 127.0.0.1"
diğer adlar --------> modemin/ISP'nin DNS'i           (hiç değişmez)
uygulama --TCP--> 127.0.0.1:443 (şeffaf tünel)        ClientHello okunur, SNI = discord.com
                  └─ gerçek IP DoH ile bulunur (1.1.1.1 / 9.9.9.9)
                  └─ ClientHello PARÇALANARAK gerçek sunucuya gönderilir
sunucu <---------> tünel <---------> uygulama         bayt bayt aynen aktarım (şifre çözülmez)
```

- **Seçici yönlendirme (varsayılan):** yalnızca engelli alan adları (Discord, Roblox ailesi ve
  birkaç sık engellenen site; alt alan adları dahil) EngelAsici'ye sorulur. Diğer tüm adlar
  normal DNS'inizle çözülür. Listede olmayan engelli siteler tarayıcıda yine açılır (PAC → proxy → DoH).
  Liste `config.json → GeneralHijackDomains` ile değiştirilebilir. `"GeneralHijackAll": true`
  önerilmez: tüm adlar uygulamaya bağlanır ve tünel yalnızca 80/443/8080 dinler.
- **Microsoft doğrudan bağlanır:** Microsoft hesabı, Store, Office, Outlook, Xbox ve Minecraft adresleri
  PAC'te `DIRECT`'tir. Ek adresler: `config.json → DirectDomains`, ör. `["ornek.com"]`.
- **Sertifika doğrulaması korunur** (uçtan uca TLS; tünel sadece bayt taşır).
- **Boşta bekleyen bağlantılar kopmaz** (Discord gateway, WebSocket, yanıt akışları); ölü
  bağlantıları TCP keepalive (30 sn) temizler.
- Yönlendirilen adlar için **AAAA/SVCB/HTTPS sorguları boş yanıtlanır** → istemci IPv4'e ve HTTP/2'ye düşer
  (QUIC/HTTP-3 devre dışı kalır, bu da engelin aşılmasını kolaylaştırır).
- **Yöntem `record` ile başlar, siteye göre değişir.** Discord (Cloudflare) iki TLS kaydına bölmeyi
  ister; Microsoft'un oturum açma sunucuları ise buna hiç yanıt vermez. 3 saniyede yanıt gelmezse
  yeni bağlantı açılıp sıradaki yöntem denenir ve sonuç o site için hatırlanır.
- **Yerel adlar korunur:** `localhost`, tek etiketli adlar, `.local/.lan/.home/.internal`,
  `*.arpa`, NCSI test adresleri yönlendirilmez, gerçek DNS'e iletilir.
- **Döngü koruması:** alan adı loopback'e çözümlenirse bağlantı reddedilir.
- **Durdurunca** PAC adresi ve DNS kuralı kaldırılır.
- **Uygulama çökerse / elektrik giderse internet kesilmez:** PAC kendiliğinden `DIRECT`'e düşer, normal
  DNS zaten değişmemiştir. Yalnızca listedeki engelli adlar, kural temizlenene kadar çözümlenmez
  (bekçi süreci, uygulamayı yeniden açmak ya da `ayarlari-geri-al.bat` temizler).

**Sınırlar (önemli)**

| Durum | Sonuç |
|---|---|
| Tarayıcıda **Güvenli DNS (DoH)** açıksa | Tarayıcı bizim DNS'imizi atlar → o tarayıcı için sistem proxy modunu kullan |
| 443'te **TLS dışı** özel protokol kullanan uygulama | SNI okunamaz → bağlantı kapanır (genel modu kapat) |
| **UDP** (ses, oyun trafiği) | Tünellenmez; Discord sesli sohbet yine çalışmaz |
| Doğrudan **IP ile** bağlanan uygulama | DNS devre dışı → tünellenmez |
| `--tunnel` ile tanılama | `curl --resolve example.com:443:127.0.0.1 https://example.com/ -I` |

**Doğrulama (gerçek makinede, v1.1.0):**

| Durum | Google, GitHub | Microsoft hesabı, Graph, Xbox | Discord, Roblox |
|---|---|---|---|
| Koruma açık | çalışıyor | çalışıyor | çalışıyor |
| Uygulama ve bekçi zorla kapatıldı | çalışıyor | çalışıyor | engelli |
| Normal kapatıldı | çalışıyor | çalışıyor | engelli |

---

## 6. Yöntem seçimi (hangi engelde hangisi?)

| Yöntem | Ne yapar | Ne zaman kullanılır |
|---|---|---|
| `record` ⭐ | ClientHello'yu 2 TLS kaydına böler | **Varsayılan**; Discord/Cloudflare. Reddeden sitelerde otomatik olarak `off` denenir |
| `sni` | Alan adının tam ortasından keser | Cloudflare bunu reddedebilir (Discord'da çalışmadı) |
| `sni-end` | SNI alanı bittikten hemen sonra keser | `sni` işe yaramazsa |
| `header` | TLS kayıt başlığından sonra (5. bayt) keser | Basit paket filtreleri |
| `fixed` | Sabit bayt konumundan keser (`--split`) | DPI SNI ayrıştırmıyorsa (5, 2, 1 deneyin) |
| `record` | ClientHello'yu 2 TLS kaydına böler | DPI TCP birleştirme yapıyorsa |
| `off` | Parçalama yok | Sadece DNS/DoH veya düz proxy gerekiyorsa |

---

## 7. Dosyalar ve ayarlar

| Yol | İçerik |
|---|---|
| `%APPDATA%\EngelAsici\config.json` | Tüm ayarlar (GUI/CLI ortak) |
| `%APPDATA%\EngelAsici\engelasici.log` | Günlük (2 MB'a ulaşınca sıfırlanır) |
| `%APPDATA%\EngelAsici\proxy-backup.json` | Sistem proxy'sinin **orijinal** hâli |
| `%APPDATA%\EngelAsici\dns-backup.json` | 1.0.x sürümünden kalan DNS yedeği (yalnızca eski ayarı onarmak için) |

`config.json` silinirse varsayılan değerler kullanılır.

### Proje yapısı

```
EngelAsici/
├─ build.ps1              csc.exe ile derleme (kilitli exe'yi otomatik yana taşır)
├─ baslat.bat             GUI'yi başlat
├─ baslat-yonetici.bat    GUI'yi yönetici olarak başlat (UAC)
├─ genel-mod-yonetici.bat GENEL MOD için yönetici başlatıcı
├─ discord-proxy.bat      Discord'u proxy ile başlat (proxy kapalıysa açar)
├─ kisayol-olustur.ps1    Masaüstü kısayollarını oluşturur
├─ test-et.bat            21 entegrasyon testi
├─ ayarlari-geri-al.bat   proxy + DNS ayarlarını geri al
├─ README.md
└─ src/
   ├─ Program.cs          giriş noktası (GUI / konsol / --general / --discord / --tunnel)
   ├─ MainForm.cs         Koyu temalı WinForms arayüzü
   ├─ Theme.cs            Koyu tema paleti, yuvarlatılmış kart/düğme, koyu başlık çubuğu
   ├─ Logo.cs             Kalkan logosu (pencere ikonu + arayüz logosu)
   ├─ Config.cs           ayar modeli + JSON kalıcılığı
   ├─ TlsFragmenter.cs    ClientHello ayrıştırma + parçalama planı
   ├─ Relay.cs            ORTAK aktarım katmanı: soket ayarı/keepalive, ilk paket, parçalı gönderim, köprü
   ├─ Adaptive.cs         siteye göre yöntem seçimi + doğrudan bağlanan alan adları (Microsoft)
   ├─ Pac.cs              PAC dosyası (PROXY; DIRECT)
   ├─ Nrpt.cs             engelli adlar için Windows DNS yönlendirme kuralı
   ├─ Guard.cs            bekçi: çökme sonrası kalan ayarları temizler
   ├─ ProxyServer.cs      HTTP CONNECT + SOCKS5 proxy (Relay üzerinde)
   ├─ DnsServer.cs        GENEL MOD: yerel DNS (yönlendirme + iletme)
   ├─ TransparentTunnel.cs GENEL MOD: şeffaf SNI geçiş tüneli (443/80)
   ├─ GeneralMode.cs      GENEL MOD orkestrasyonu + güvenlik ağı
   ├─ DiscordLauncher.cs  Discord'u yeniden başlatır (sınırlı modda --proxy-server ile)
   ├─ NetUtil.cs          ad çözümleme + zaman aşımlı bağlantı
   ├─ Doh.cs              DNS-over-HTTPS istemcisi (+önbellek, IP-only mod)
   ├─ SystemProxy.cs      WinINET/WinHTTP proxy yönetimi + yedek + ölü ayar onarımı
   ├─ DnsSetup.cs         isteğe bağlı sistem DoH ayarı + 1.0.x'ten kalan DNS'in onarımı
   ├─ SelfTest.cs         21 entegrasyon testi
   ├─ Proc.cs             süreç/PowerShell yardımcıları, UAC
   ├─ Enums.cs            SplitMode
   └─ Log.cs              günlükleyici
```

---

## 8. Testler

```bat
test-et.bat          :: veya: EngelAsici-cli.exe --selftest
```

Kapsanan testler:

1. ClientHello ayrıştırma (SNI bulma + kesme noktası doğrulaması)
2. TLS kayıt bölme bütünlüğü (iki kayıt → orijinal handshake)
3. HTTP CONNECT + TLS parçalama (hedefte 2 ayrı segment doğrulaması)
4. SOCKS5 + TLS parçalama
5. Düz HTTP + Host başlığı parçalama
6. Sabit konum / çok parçalı mod
7. DoH çözümleme
8. **Gerçek** TLS el sıkışması (`example.com`, internet gerekir)
9. **Genel mod DNS** yönlendirme (A → 127.0.0.1, AAAA → boş)
10. **Genel mod şeffaf tünel** (gerçek TLS el sıkışması + ClientHello parçalama)
11. Cloudflare/Discord uyumu (`record` modu, gerçek discord.com)
12. Soket mirası (orphan port) koruması
13. DNS zehirlenmesine karşı DoH önceliği
14. Speedtest (:8080) tüneli
15. **Boşta bekleyen bağlantı kopmaz** (12 sn sessizlik sonrası veri geçer)
16. **Seçici DNS yönlendirme** + DNS canlılık sondası
17. Var olmayan ad diğerlerini düşürmez; ISP engel adresi kullanılmaz
18. **Bölünmüş ClientHello'yu reddeden sunucuda yöntem değişir** ve hatırlanır
19. **Microsoft oturum açma** (`record` modunda, gerçek sunucular)
20. PAC: Microsoft doğrudan, diğerleri `PROXY; DIRECT`
21. NRPT kuralı yalnızca listedeki adları kapsar

> Testler ortamdaki `HTTP(S)_PROXY` değişkenlerinden etkilenmez (`curl --noproxy "*"`).

---

## 9. Sorun giderme

| Belirti | Çözüm |
|---|---|
| `502 Bad Gateway` | Hedef ad çözümlenemedi → `--dns cloudflare` veya DoH aç; `--verbose` ile bak |
| Uygulama kapalıyken internet yok | 1.0.x'ten kalan ayar olabilir: uygulamayı bir kez açın (onarır) veya `ayarlari-geri-al.bat` |
| Microsoft hesabı/Store/Office açılmıyor | v1.1.0'a güncelleyin; başka bir site proxy ile bozuluyorsa `DirectDomains`'e ekleyin |
| Site hâlâ açılmıyor | Yöntemi `record`, sonra `fixed 5` dene; `--delay` 25 → 40 |
| Sayfalar yavaş | `--delay 10`, `--fragments 2`; gerekmiyorsa `--mode off` |
| Discord/Steam açılmıyor | **Korumayı Aç** — açık Discord otomatik olarak yeniden başlatılır |
| Discord bağlanıyor ama "sonsuz bağlanıyor" | Discord'u kapatıp **Korumayı Kapat → Korumayı Aç** yapın (yeniden başlatma tetiklenir) |
| Discord "sonsuz bağlanıyor" | `--verbose` ile `gateway.discord.gg` CONNECT satırına bak; yöntemi `record` yap; sesli kanal beklenen çalışmaz (UDP) |
| Koruma kapandıktan sonra Discord bağlanmıyor | Beklenen: Discord engellidir. Korumayı açın |
| Genel modda bir site açılmıyor | Uygulama TLS dışı protokol kullanıyor olabilir; `--verbose` günlüğüne bak, o uygulama için proxy modunu kullan |
| Genel modda DNS çalışmıyor | 53 portu başka yazılımda (Pi-hole, Docker, ICS) olabilir → o yazılımı kapat veya sistem proxy modunu kullan |
| Tarayıcı genel modu yok sayıyor | Tarayıcıda "Güvenli DNS/DoH" ve "Always use secure connections" ayarlarını kapat |
| Genel mod açıkken engelli site yine engelli | Tarayıcıyı kapatıp açın (kendi DNS önbelleği); `ipconfig /flushdns` |
| "Port kullanımda" | Uygulama artık **otomatik** olarak 127.0.0.2… veya ::1 adresine ve boş bir porta geçer; `--ports` ile durumu görebilirsiniz |
| Speedtest "sunucu bulunamadı" / `10061` | Genel mod artık **:8080**'i de tüneller ve sistem proxy'sini açar (tarayıcıda speedtest.net çalışır) |
| Kapsamlı test | `tests\tam-test.ps1` — 53 kontrol: DNS/hijack/bypass, 13 site, HTTP(80), Discord uçları, hız, eşzamanlılık, proxy/SOCKS5, WebSocket, Speedtest :8080. Sonuç dosyası: `%TEMP%\tam-test.txt` |
| Discord "bağlanılamıyor" | Sistem DNS'i zehirli olsa bile tüm uç noktalar **DoH ile** gerçek IP'ye çözülür (195.175.254.2 artık kullanılmaz) + Discord proxy ile yeniden başlatılır |
| İnternet "yavaşladı" | Tünel soket tamponları **sabitlenmez** (SO_RCVBUF vermek Windows autotuning'i kapatıp hızı `tampon/RTT` ile sınırlar). Düzeltildi: tünel ~9 MB/s → ~25 MB/s |
| "Port kullanımda" | `--port 8900` gibi başka port seç |
| DNS geri alınamıyor | Yönetici olarak çalıştır (`baslat-yonetici.bat`) |
| Antivirüs uyarısı | Yerel ağ dinleyen imzasız bir araç olduğu için yanlış pozitif olabilir; kaynak kod açık |

---

## 10. Sınırlar ve yasal not

- **IP tabanlı engelleme:** Site doğrudan IP ile engelleniyorsa (SNI'dan bağımsız) DPI atlatma
  yeterli olmaz; VPN/proxy zinciri gerekir.
- **QUIC / HTTP-3 (UDP 443):** Proxy'ler UDP taşımaz. Chrome/Edge HTTP-3 kullanmaya çalışırsa
  engel aşılamaz. Gerekirse tarayıcıda HTTP-3'ü kapatın
  (`chrome://flags` → *Experimental QUIC protocol* → Disabled) veya `edge://flags` eşdeğeri.
- **Sürücü tabanlı değildir:** Ham soket kullanan oyunlar/programlar bu araçtan geçmez.
- **DNS:** DNS tabanlı engeller için `--dns cloudflare` (yönetici) veya tarayıcıda "Güvenli DNS".
- **Ookla Speedtest CLI:** İkili (binary) protokol kullanır, sunuculara **IP:8080** ile bağlanır ve
  proxy desteklemez → bizim alan adı tabanlı tünelimizden geçemez. **Tarayıcıdan speedtest.net**
  çalışır (sistem proxy'si + tünel :8080 destekli).
- **Yasal:** Bu araç, internet sansürünü aşmak ve gizliliği korumak amacıyla geliştirilmiştir.
  Bulunduğunuz ülkenin mevzuatına uymak kullanıcının sorumluluğundadır.

---

## 11. Teknik referanslar

- TLS 1.3 — RFC 8446 (ClientHello, SNI uzantısı, kayıt katmanı)
- SOCKS5 — RFC 1928 / RFC 1929
- DNS-over-HTTPS JSON API — Cloudflare / Google (RFC 8484 uyumlu)
- GoodbyeDPI yaklaşımı: `--frag-by-sni`, `--set-ttl`, `--native-frag`


