using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace EngelAsici
{
    /// <summary>
    /// DNS-over-HTTPS (RFC 8484 JSON API) ile ad çözümleme.
    /// DNS zehirlenmesi/engellemesi olduğunda sistem DNS'ine yedek yoldur.
    /// </summary>
    public static class Doh
    {
        private sealed class Endpoint
        {
            public string Url;
            public string HostHeader;
        }

        private static readonly Endpoint[] Endpoints = new Endpoint[]
        {
            new Endpoint { Url = "https://1.1.1.1/dns-query", HostHeader = "cloudflare-dns.com" },
            new Endpoint { Url = "https://cloudflare-dns.com/dns-query", HostHeader = null },
            new Endpoint { Url = "https://dns.google/resolve", HostHeader = null },
            // Google'ın JSON API'si /resolve'dur; /dns-query yalnızca tel formatı kabul eder (400 döner)
            new Endpoint { Url = "https://8.8.8.8/resolve", HostHeader = "dns.google" }
        };

        static Doh()
        {
            try
            {
                // .NET varsayılanı 2 bağlantı/ana makine → yoğun trafikte DoH kuyruğa girip
                // zaman aşımına uğruyordu. CLI yollarında da geçerli olsun.
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }
        }

        /// <summary>
        /// Genel modda true: yalnızca IP adresiyle erişilen DoH uçları kullanılır.
        /// (Sistem DNS'i kendimize yönlendirdiğimiz için alan adı çözümü sonsuz döngü yaratır.)
        /// </summary>
        public static bool UseLiteralEndpointsOnly { get; set; }

        private sealed class CacheEntry
        {
            public IPAddress[] Addresses;
            public DateTime Expires;
        }

        private static readonly Dictionary<string, CacheEntry> Cache =
            new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly object CacheLock = new object();

        /// <summary>Son başarılı uç nokta (her istekte 4 uç denemeyi önler).</summary>
        private static int _lastGoodEndpoint = -1;

        /// <summary>Başarısız alan adları için kısa süreli negatif önbellek (fırtınayı önler).</summary>
        private static readonly Dictionary<string, DateTime> NegativeCache =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Sonuçları 10 dakika, başarısızlıkları 60 saniye önbelleğe alarak çözer.</summary>
        public static IPAddress[] ResolveCached(string host)
        {
            lock (CacheLock)
            {
                CacheEntry entry;
                if (Cache.TryGetValue(host, out entry) && entry.Expires > DateTime.UtcNow)
                    return entry.Addresses;

                DateTime until;
                if (NegativeCache.TryGetValue(host, out until) && until > DateTime.UtcNow)
                    return new IPAddress[0];
            }

            bool definitive;
            IPAddress[] addresses = Resolve(host, out definitive);

            lock (CacheLock)
            {
                // Uzun oturumlarda sözlükler sınırsız büyümesin
                if (Cache.Count > 4096) Cache.Clear();
                if (NegativeCache.Count > 1024) NegativeCache.Clear();

                if (addresses.Length > 0)
                {
                    Cache[host] = new CacheEntry
                    {
                        Addresses = addresses,
                        Expires = DateTime.UtcNow.AddMinutes(10)
                    };
                    NegativeCache.Remove(host);
                }
                else if (definitive)
                {
                    // Yalnızca sunucu "kayıt yok" dediyse. Geçici ağ hatasını 60 sn "yok" saymak,
                    // çalışan siteleri (claude.ai, gateway.discord.gg) bir dakika kesiyordu.
                    NegativeCache[host] = DateTime.UtcNow.AddSeconds(60);
                }
            }

            return addresses;
        }

        /// <summary>Tek adın kaydını unutur (bağlanılamayan adres yeniden çözülsün).</summary>
        public static void Forget(string host)
        {
            lock (CacheLock) { Cache.Remove(host); NegativeCache.Remove(host); }
        }

        public static void ClearCache()
        {
            lock (CacheLock)
            {
                Cache.Clear();
                NegativeCache.Clear();
                _lastGoodEndpoint = -1;
            }
        }

        /// <summary>Tüm DoH uçları üst üste başarısızsa kısa süre hiç denemeyiz (fırtına koruması).</summary>
        private static DateTime _globalBlockUntil = DateTime.MinValue;

        public static IPAddress[] Resolve(string host)
        {
            bool definitive;
            return Resolve(host, out definitive);
        }

        /// <param name="definitive">Sunucu kesin yanıt verdi mi? (kayıt yok / NXDOMAIN dahil)</param>
        private static IPAddress[] Resolve(string host, out bool definitive)
        {
            definitive = false;
            lock (CacheLock)
            {
                if (DateTime.UtcNow < _globalBlockUntil) return new IPAddress[0];
            }

            // Önce son başarılı uç noktayı dene
            int start = 0;
            lock (CacheLock) start = _lastGoodEndpoint >= 0 ? _lastGoodEndpoint : 0;

            for (int attempt = 0; attempt < Endpoints.Length; attempt++)
            {
                int index = (start + attempt) % Endpoints.Length;
                Endpoint ep = Endpoints[index];

                lock (CacheLock)
                {
                    if (UseLiteralEndpointsOnly && ep.HostHeader == null) continue;
                }

                try
                {
                    IPAddress[] ips = Query(ep, host, out definitive);
                    if (ips.Length > 0 || definitive)
                    {
                        // "Kayıt yok" da geçerli yanıttır: diğer uçları denemek ve tüm DoH'u
                        // 500 ms kapatmak, o sırada açılan BAŞKA siteleri de düşürüyordu.
                        lock (CacheLock) _lastGoodEndpoint = index;
                        Log.Debug("DoH {0}: {1} -> {2}", ep.Url, host, ips.Length > 0 ? ips[0].ToString() : "kayıt yok");
                        return ips;
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("DoH {0} basarisiz: {1}", ep.Url, ex.Message);
                }
            }

            // Hepsi başarısız: çok kısa süre yeni deneme yapma (fırtına koruması, agresif değil)
            lock (CacheLock)
            {
                if (DateTime.UtcNow >= _globalBlockUntil)
                    Log.Debug("DoH uçlarına erişilemedi; 500 ms beklenecek.");
                _globalBlockUntil = DateTime.UtcNow.AddMilliseconds(500);
            }

            return new IPAddress[0];
        }

        /// <summary>
        /// Ham DNS sorgusunu DoH (tel formatı, POST application/dns-message) ile gönderir.
        /// UDP 53 engelliyse bile TXT/PTR/SRV gibi tüm kayıt tipleri çalışır.
        /// </summary>
        public static byte[] ResolveWire(byte[] query)
        {
            if (query == null || query.Length < 12) return null;

            string[] endpoints = new string[]
            {
                "https://1.1.1.1/dns-query",
                "https://8.8.8.8/dns-query",
                "https://dns.google/dns-query"
            };

            foreach (string url in endpoints)
            {
                // Genel modda sistem DNS'i bize yönlendirili: ad tabanlı uç (dns.google) döngü yaratır
                if (UseLiteralEndpointsOnly && url.IndexOf("dns.google", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "POST";
                    req.Proxy = null;
                    req.ContentType = "application/dns-message";
                    req.Accept = "application/dns-message";
                    req.Timeout = 2500;
                    req.ReadWriteTimeout = 2500;
                    req.KeepAlive = true;      // TLS bağlantısını yeniden kullan (her sorguda el sıkışma yok)
                    req.ContentLength = query.Length;      // chunked yerine sabit uzunluk (CF kabul eder)

                    using (Stream s = req.GetRequestStream())
                        s.Write(query, 0, query.Length);

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream rs = resp.GetResponseStream())
                    {
                        MemoryStream ms = new MemoryStream();
                        rs.CopyTo(ms);
                        byte[] data = ms.ToArray();
                        if (data != null && data.Length > 12) return data;
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("DoH (tel formatı) hatası {0}: {1}", url, ex.Message);
                }
            }

            return null;
        }

        /// <summary>
        /// Arka planda IP çözümlemesi başlatır (DNS yönlendirmesi yapıldığı anda çağrılır).
        /// İstemci bağlanana kadar IP hazır olur → tünel beklemez, bağlantı düşmez.
        /// </summary>
        public static void Prefetch(string host)
        {
            if (string.IsNullOrEmpty(host)) return;

            lock (CacheLock)
            {
                CacheEntry entry;
                if (Cache.TryGetValue(host, out entry) && entry.Expires > DateTime.UtcNow) return;
                if (_prefetchingContains(host)) return;
                _prefetchingAdd(host);
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try { ResolveCached(host); }
                catch { }
                finally { lock (CacheLock) { _prefetching.Remove(host); } }
            });
        }

        private static readonly HashSet<string> _prefetching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool _prefetchingContains(string host)
        {
            if (_prefetching.Count > 512) _prefetching.Clear();
            return _prefetching.Contains(host);
        }

        private static void _prefetchingAdd(string host) { _prefetching.Add(host); }

        private static IPAddress[] Query(Endpoint ep, string host, out bool definitive)
        {
            string url = ep.Url + "?name=" + Uri.EscapeDataString(host) + "&type=A";
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = 2500;
            req.ReadWriteTimeout = 2500;
            req.Accept = "application/dns-json";
            req.UserAgent = "EngelAsici/1.0";
            req.KeepAlive = true;              // bağlantı havuzu: DoH gecikmesi ~1 RTT'ye iner
            if (ep.HostHeader != null) req.Host = ep.HostHeader;

            using (WebResponse resp = req.GetResponse())
            using (System.IO.Stream s = resp.GetResponseStream())
            using (System.IO.StreamReader r = new System.IO.StreamReader(s, Encoding.UTF8))
            {
                return ParseAnswers(r.ReadToEnd(), out definitive);
            }
        }

        internal static IPAddress[] ParseAnswers(string json, out bool definitive)
        {
            definitive = false;
            List<IPAddress> ips = new List<IPAddress>();
            if (string.IsNullOrEmpty(json)) return ips.ToArray();

            Dictionary<string, object> root;
            try
            {
                root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            }
            catch
            {
                return ips.ToArray();
            }
            if (root == null) return ips.ToArray();

            object statusObj;
            if (root.TryGetValue("Status", out statusObj))
            {
                string status = Convert.ToString(statusObj);
                definitive = status == "0" || status == "3";      // NOERROR / NXDOMAIN
            }

            object answerObj;
            if (!root.TryGetValue("Answer", out answerObj)) return ips.ToArray();

            object[] answers = answerObj as object[];
            if (answers == null) return ips.ToArray();

            foreach (object entry in answers)
            {
                Dictionary<string, object> item = entry as Dictionary<string, object>;
                if (item == null) continue;

                object typeObj, dataObj;
                if (!item.TryGetValue("type", out typeObj)) continue;
                if (!item.TryGetValue("data", out dataObj)) continue;

                int type;
                try { type = Convert.ToInt32(typeObj); }
                catch { continue; }
                if (type != 1 && type != 28) continue;   // A / AAAA

                IPAddress ip;
                if (IPAddress.TryParse(Convert.ToString(dataObj), out ip))
                    ips.Add(ip);
            }
            return ips.ToArray();
        }
    }
}
