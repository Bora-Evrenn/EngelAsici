using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace EngelAsici
{
    /// <summary>
    /// GENEL MOD: DNS yönlendirme + şeffaf SNI tüneli.
    /// Proxy ayarı yapılamayan uygulamalar (Discord, oyunlar, mağaza uygulamaları)
    /// dahil, sistem DNS'ini kullanan TÜM uygulamalar için DPI atlatma sağlar.
    /// </summary>
    public sealed class GeneralMode
    {
        private readonly AppConfig _cfg;
        private DnsServer _dns;
        private TransparentTunnel _tunnel;
        private bool _dnsApplied;
        public GeneralMode(AppConfig cfg)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            _cfg = cfg;
        }

        public bool Running
        {
            get { return _tunnel != null && _tunnel.Running; }
        }

        public DnsServer Dns { get { return _dns; } }
        public TransparentTunnel Tunnel { get { return _tunnel; } }

        public void Start()
        {
            Stopwatch total = Stopwatch.StartNew();

            if (!Admin.IsElevated)
            {
                throw new InvalidOperationException(
                    "Genel mod için yönetici yetkisi gerekir (sistem DNS'i değiştirilir).\n" +
                    "Arayüzdeki \"Yönetici olarak yeniden başlat\" düğmesini kullanın.");
            }

            if (_cfg.GeneralDnsPort != 53)
                Log.Warn("Uyarı: Genel modda DNS portu 53 olmalıdır (sistem ayarı port belirtemez).");

            // 0) Port hazırlığı MainForm.StartProtection'da YAPILDI (tekrar netstat çalıştırmayalım)
            string guardMessage = string.Empty;

            // 0b) Hangi loopback ailesi kullanılabilir? (127.0.0.1 orphan ise ::1'e geç)
            List<int> probePorts = new List<int>();
            probePorts.Add(_cfg.GeneralHttpsPort);
            probePorts.Add(_cfg.GeneralHttpPort);
            if (_cfg.GeneralSpeedPort > 0) probePorts.Add(_cfg.GeneralSpeedPort);
            IPAddress address = PortUtil.PickHijackAddress(probePorts.ToArray(), _cfg.GeneralDnsPort);

            if (address == null)
            {
                throw new InvalidOperationException(
                    "53/80/443 portları hem 127.0.0.1 hem de ::1 üzerinde kullanımda.\r\n\r\n" +
                    "Bu genelde zorla kapatılmış eski bir sürümden kalan \"orphan\" soketlerdir.\r\n" +
                    "Bir kez bilgisayarı yeniden başlatmak gerekir; sonrasında bu durum tekrarlanmaz.");
            }

            bool ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
            Log.Info("Genel mod adresi: {0}{1}", address,
                ipv6 ? "  (127.0.0.1 portları doluydu → IPv6 loopback kullanılıyor)" : "");

            // 1) Önce kendi DNS sunucumuzu ayağa kaldır (sistem DNS'i hâlâ eski)
            _dns = new DnsServer(address, address, _cfg.GeneralDnsPort, true);
            _dns.HijackAll = _cfg.GeneralHijackAll;
            _dns.SetHijackDomains(_cfg.GeneralHijackDomains);
            if (_cfg.GeneralHijackAll)
                Log.Warn("Genel mod: TÜM alan adları tünele yönlendiriliyor (80/443/8080 dışı portlar çalışmaz).");
            else
                Log.Info("Genel mod: {0} alan adı (ve alt alan adları) tünele yönlendiriliyor; diğerlerine DoH ile gerçek IP verilir.",
                    _cfg.GeneralHijackDomains == null ? 0 : _cfg.GeneralHijackDomains.Length);
            try
            {
                _dns.Start();
            }
            catch (Exception ex)
            {
                _dns = null;
                throw new InvalidOperationException(
                    "DNS sunucusu " + address + ":" + _cfg.GeneralDnsPort + " üzerinde açılamadı: " + ex.Message);
            }

            if (!_dns.SelfTest())
            {
                _dns.Stop();
                _dns = null;
                throw new InvalidOperationException("DNS sunucusu kendini doğrulayamadı.");
            }

            // 2) Şeffaf tünel (443 ve 80 — Steam/CDN indirmeleri ve CRL/OCSP için 80 şart)
            AppConfig tunnelCfg = _cfg.Clone();

            if (string.Equals(tunnelCfg.Mode, "sni", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tunnelCfg.Mode, "sni-end", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("Genel mod: Cloudflare/Discord uyumu için 'record' yöntemi kullanılıyor.");
                tunnelCfg.Mode = "record";
            }

            _tunnel = new TransparentTunnel(tunnelCfg);
            _tunnel.BindAddress = address;
            _tunnel.DnsHint = _dns;                 // Host'suz isteklerde hedef ipucu
            List<int> ports = new List<int>();
            ports.Add(_cfg.GeneralHttpsPort);
            ports.Add(_cfg.GeneralHttpPort);      // HTTP (80) her zaman tünellenir
            // Speedtest ve bazı oyun/mağaza sunucuları 8080 kullanır; DNS ile 127.0.0.1'e
            // yönlendirildikleri için bu port da dinlenmezse "bağlantı reddedildi" olur.
            if (_cfg.GeneralSpeedPort > 0 && _cfg.GeneralSpeedPort != _cfg.GeneralHttpPort
                && _cfg.GeneralSpeedPort != _cfg.GeneralHttpsPort)
                ports.Add(_cfg.GeneralSpeedPort);
            _tunnel.Start(ports);

            // 3) Sistem DNS'ini kendimize çevir (iki loopback ailesi birlikte → ISP'nin IPv6 DNS'i devre dışı)
            IPAddress extra = _dns.SecondaryListenerActive
                ? (ipv6 ? IPAddress.Loopback : IPAddress.IPv6Loopback)
                : null;
            _dnsApplied = DnsSetup.SetHijackDns(address, extra);
            if (!_dnsApplied)
            {
                Stop();
                throw new InvalidOperationException(
                    "Sistem DNS ayarları değiştirilemedi (yönetici yetkisi / ağ arabirimi sorunu).");
            }

            // 4) Artık sistem DNS'i kendimiz: DoH uçlarını IP adresiyle sınırla (döngü önleme)
            Doh.UseLiteralEndpointsOnly = true;
            Doh.ClearCache();
            NetUtil.ForceDohFirst = true;
            NetUtil.ClearCache();

            Log.Info("GENEL MOD ETKİN - sistem DNS'i {0} adresine yönlendirildi.", address);
            Log.Info("Discord, oyunlar ve tüm uygulamalar artık proxy ayarı olmadan tünelleniyor.");
            Log.Info("Genel mod hazır ({0} ms).", total.ElapsedMilliseconds);
            Log.Warn("Not: Genel mod açıkken internet bu uygulamaya bağlıdır. " +
                     "Kapatmadan önce \"Durdur\"a basın (DNS otomatik geri döner).");
        }

        public void Stop()
        {
            Doh.UseLiteralEndpointsOnly = false;
            NetUtil.ForceDohFirst = false;
            NetUtil.ClearCache();

            if (_dnsApplied)
            {
                bool restored = false;
                try { restored = DnsSetup.Restore(); }
                catch (Exception ex) { Log.Warn("DNS geri yüklenemedi: {0}", ex.Message); }
                _dnsApplied = false;

                // Güvence: DNS hâlâ 127.0.0.1'de kaldıysa interneti kurtarmak için DHCP'ye sıfırla
                try
                {
                    if (!restored || DnsSetup.PointingToLoopback())
                    {
                        Log.Warn("DNS eski hâline dönmedi; otomatik (DHCP) ayarına sıfırlanıyor...");
                        DnsSetup.ResetLoopbackDns();
                    }
                }
                catch { }
            }

            if (_tunnel != null)
            {
                try { _tunnel.Stop(); } catch { }
                _tunnel = null;
            }

            if (_dns != null)
            {
                try { _dns.Stop(); } catch { }
                _dns = null;
            }

            Log.Info("Genel mod kapatıldı; DNS ayarları eski hâline döndü.");
        }

        /// <summary>Genel mod açıkken DNS/tünel istatistikleri.</summary>
        public string DescribeStats()
        {
            if (_tunnel == null || _dns == null) return "Genel mod: kapalı";

            return string.Format(
                "Genel mod: bağlantı {0} (parçalanan {1}), DNS sorgu {2} (yönlendirilen {3})",
                _tunnel.TotalConnections, _tunnel.FragmentedPayloads,
                _dns.TotalQueries, _dns.HijackedQueries);
        }
    }
}
