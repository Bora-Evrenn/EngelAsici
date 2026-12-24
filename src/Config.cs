using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace EngelAsici
{
    /// <summary>
    /// Uygulama yapılandırması. %APPDATA%\EngelAsici\config.json içinde saklanır.
    /// </summary>
    public sealed class AppConfig
    {
        // --- Proxy ---
        public string BindAddress = "127.0.0.1";
        public int Port = 8899;
        public bool EnableHttpProxy = true;
        public bool EnableSocks5 = true;

        // --- Parçalama (DPI atlatma) ---
        /// <summary>"sni" | "sni-end" | "header" | "fixed" | "record" | "off"</summary>
        public string Mode = "record";
        public int SplitPosition = 3;
        public int Fragments = 2;
        public int FragmentDelayMs = 25;

        // --- HTTP (şifresiz) host başlığı parçalama ---
        public bool SplitHttpHost = true;

        // --- Sistem entegrasyonu ---
        public bool ApplySystemProxy = true;
        public bool ApplyWinHttpProxy = false;
        public bool ApplyDohDns = false;
        public string DohProvider = "cloudflare";

        // --- Genel mod (tüm uygulamalar: DNS yönlendirme + şeffaf tünel) ---
        public bool GeneralMode = false;
        public bool GeneralIncludeHttp = false;
        public int GeneralDnsPort = 53;
        public int GeneralHttpsPort = 443;
        public int GeneralHttpPort = 80;
        /// <summary>Speedtest/oyun sunucuları gibi standart dışı HTTP portları için ek tünel portu (0 = kapalı).</summary>
        public int GeneralSpeedPort = 8080;

        /// <summary>
        /// true: TÜM alan adları tünele yönlendirilir (eski davranış). Tünel yalnızca 80/443/8080
        /// dinlediği için başka port kullanan her şey (NTP, SSH, e-posta, oyunlar) bozulur.
        /// false (varsayılan): yalnızca <see cref="GeneralHijackDomains"/> tünele gider; diğer
        /// adlara DoH ile GERÇEK IP verilir (DNS zehirlenmesi yine aşılır, hiçbir port kırılmaz).
        /// </summary>
        public bool GeneralHijackAll = false;

        /// <summary>Tünele yönlendirilecek alan adları (alt alan adları dahil).</summary>
        public string[] GeneralHijackDomains = null;

        public static readonly string[] DefaultHijackDomains = new string[]
        {
            // Discord
            "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media",
            "discordcdn.com", "discord.dev", "discord.new", "discord.gift", "discord.co",
            "discordstatus.com", "dis.gd", "discord-attachments-uploads-prd.storage.googleapis.com",
            // Roblox
            "roblox.com", "rbxcdn.com", "rbx.com", "robloxlabs.com", "roblox.qq.com", "rbxtrk.com",
            // Diğer sık engellenenler
            "wattpad.com", "imgur.com", "pastebin.com", "archive.org", "archive.ph"
        };

        /// <summary>
        /// Proxy'den geçmeden doğrudan bağlanacak EK alan adları (Microsoft adresleri zaten
        /// <see cref="EngelAsici.DirectDomains"/> içinde yerleşiktir).
        /// </summary>
        public string[] DirectDomains = null;

        // --- Diğer ---
        public bool Verbose = false;

        public static string ConfigPath
        {
            get { return Path.Combine(Log.DataDirectory, "config.json"); }
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    AppConfig loaded = new JavaScriptSerializer().Deserialize<AppConfig>(json);
                    if (loaded != null) cfg = loaded;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Ayar dosyası okunamadı, varsayılanlar kullanılacak: {0}", ex.Message);
            }
            cfg.Normalize();
            return cfg;
        }

        public void Save()
        {
            try
            {
                string json = new JavaScriptSerializer().Serialize(this);
                File.WriteAllText(ConfigPath, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Log.Warn("Ayar dosyası yazılamadı: {0}", ex.Message);
            }
        }

        public void Normalize()
        {
            if (string.IsNullOrEmpty(BindAddress)) BindAddress = "127.0.0.1";
            if (Port < 1 || Port > 65535) Port = 8899;
            // Varsayılan "record" (alan değeriyle tutarlı; Discord/Cloudflare'de çalışan tek yöntem)
            if (Mode == null) Mode = "record";
            Mode = Mode.Trim().ToLowerInvariant();
            if (Mode != "sni" && Mode != "sni-end" && Mode != "header" && Mode != "fixed" &&
                Mode != "record" && Mode != "off")
                Mode = "record";
            if (SplitPosition < 1) SplitPosition = 1;
            if (SplitPosition > 4096) SplitPosition = 4096;
            if (Fragments < 1) Fragments = 1;
            if (Fragments > 16) Fragments = 16;
            if (FragmentDelayMs < 0) FragmentDelayMs = 0;
            if (FragmentDelayMs > 2000) FragmentDelayMs = 2000;
            if (DohProvider == null) DohProvider = "cloudflare";
            DohProvider = DohProvider.Trim().ToLowerInvariant();
            if (GeneralDnsPort < 1 || GeneralDnsPort > 65535) GeneralDnsPort = 53;
            if (GeneralHttpsPort < 1 || GeneralHttpsPort > 65535) GeneralHttpsPort = 443;
            if (GeneralHttpPort < 1 || GeneralHttpPort > 65535) GeneralHttpPort = 80;
            if (GeneralSpeedPort < 0 || GeneralSpeedPort > 65535) GeneralSpeedPort = 8080;
            if (GeneralHijackDomains == null || GeneralHijackDomains.Length == 0)
                GeneralHijackDomains = (string[])DefaultHijackDomains.Clone();
        }

        public Enums.SplitMode ToSplitMode()
        {
            switch (Mode)
            {
                case "sni": return Enums.SplitMode.Sni;
                case "sni-end": return Enums.SplitMode.SniEnd;
                case "header": return Enums.SplitMode.Header;
                case "fixed": return Enums.SplitMode.Fixed;
                case "record": return Enums.SplitMode.Record;
                default: return Enums.SplitMode.Off;
            }
        }

        public AppConfig Clone()
        {
            return (AppConfig)MemberwiseClone();
        }

        /// <summary>Komut satırı/GUI için kısa özet.</summary>
        public string Describe()
        {
            if (GeneralMode)
            {
                return string.Format(
                    "{0}:{1} | GENEL MOD (DNS :{2}, tünel :{3}{4}{5}) | mod={6} | parça={7} | gecikme={8}ms",
                    BindAddress, Port, GeneralDnsPort, GeneralHttpsPort,
                    GeneralIncludeHttp ? "+" + GeneralHttpPort : "",
                    GeneralSpeedPort > 0 ? "+" + GeneralSpeedPort : "",
                    Mode, Fragments, FragmentDelayMs);
            }

            return string.Format(
                "{0}:{1} | mod={2}{3} | parça={4} | gecikme={5}ms | http={6} socks={7}",
                BindAddress, Port, Mode,
                Mode == "fixed" ? "(" + SplitPosition + ")" : "",
                Fragments, FragmentDelayMs,
                EnableHttpProxy ? "açık" : "kapalı",
                EnableSocks5 ? "açık" : "kapalı");
        }
    }
}
