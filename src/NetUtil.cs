using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace EngelAsici
{
    /// <summary>
    /// Ad çözümleme (sistem DNS -> gerekirse DoH) ve zaman aşımlı TCP bağlantısı.
    /// </summary>
    public static class NetUtil
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);

        private const int HandleFlagInherit = 0x1;

        /// <summary>
        /// Soketin alt süreçlere (netstat/PowerShell/taskkill...) miras kalmasını engeller.
        /// Aksi hâlde uygulama kapansa bile çocuk süreç soketi tutar ve portlar "orphan" kalır.
        /// </summary>
        public static void DisableInheritance(System.Net.Sockets.Socket socket)
        {
            if (socket == null) return;
            try { SetHandleInformation(socket.Handle, HandleFlagInherit, 0); }
            catch { }
        }
        // Ad çözümleme önbelleği: 5 dk TTL + boyut sınırı. (Süresiz tutulduğunda CDN IP'leri
        // değişince saatlerce ölü uca bağlanılıyor ve sözlük sınırsız büyüyordu.)
        private static readonly Dictionary<string, KeyValuePair<IPAddress[], DateTime>> Cache =
            new Dictionary<string, KeyValuePair<IPAddress[], DateTime>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();
        private const int CacheTtlSeconds = 300;
        private const int CacheMaxEntries = 4096;

        /// <summary>Sistem DNS sonuç vermezse DoH ile dene.</summary>
        public static bool DohFallbackEnabled = true;

        /// <summary>
        /// Genel modda true: önce DoH ile çöz (sistem DNS'i kendimiz olduğu için
        /// aksi hâlde proxy kendine bağlanıp döngü oluşturur).
        /// </summary>
        public static bool ForceDohFirst = false;

        /// <summary>
        /// Proxy modunda da DoH'yi ÖNCE dene (varsayılan). Sistem DNS'i zehirliyse
        /// (ISP engel sayfası, ör. 195.175.254.2) gerçek IP'yi DoH verir; sistem cevabı
        /// yedek olarak sona eklenir. DoH erişilemezse sistem cevabına düşülür.
        /// </summary>
        public static bool PreferDoh = true;

        /// <summary>Her adres denemesi için bağlantı zaman aşımı.</summary>
        public static int ConnectTimeoutMs = 5000;

        /// <summary>IPv4 adresleri IPv6'dan önce dene (uyumluluk).</summary>
        public static bool PreferIpv4 = true;

        public static void ClearCache()
        {
            lock (Sync) Cache.Clear();
            DnsServer.ClearCaches();
        }

        /// <summary>Bağlanılamayan adın kayıtlarını siler; sonraki deneme yeniden çözer.</summary>
        public static void Forget(string host)
        {
            if (string.IsNullOrEmpty(host)) return;
            lock (Sync) Cache.Remove(host);
            DnsServer.Forget(host);
        }

        public static bool TryParseIp(string host, out IPAddress ip)
        {
            ip = null;
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim();
            if (h.Length > 2 && h[0] == '[' && h[h.Length - 1] == ']')
                h = h.Substring(1, h.Length - 2);
            return IPAddress.TryParse(h, out ip);
        }

        public static IPAddress[] Resolve(string host, out string source)
        {
            source = "sistem DNS";
            IPAddress ip;
            if (TryParseIp(host, out ip))
            {
                source = "IP";
                return new IPAddress[] { ip };
            }

            lock (Sync)
            {
                KeyValuePair<IPAddress[], DateTime> cached;
                if (Cache.TryGetValue(host, out cached))
                {
                    if (cached.Value > DateTime.UtcNow)
                    {
                        source = "onbellek";
                        return cached.Key;
                    }
                    Cache.Remove(host);
                }
            }

            IPAddress[] ips;
            bool dohFirst = ForceDohFirst || PreferDoh;
            if (dohFirst)
            {
                // DoH önce: sistem DNS'i zehirli olabilir ve hız için fazladan sorgu yapmayalım
                try { ips = Filter(DnsServer.ResolveBest(host)); }
                catch (Exception ex)
                {
                    Log.Debug("DoH öncelikli çözümleme hatası ({0}): {1}", host, ex.Message);
                    ips = new IPAddress[0];
                }

                if (ips.Length == 0 && DohFallbackEnabled && !ForceDohFirst)
                {
                    try
                    {
                        IPAddress[] doh = Doh.Resolve(host);
                        if (doh.Length > 0) ips = Filter(doh);
                    }
                    catch (Exception ex) { Log.Debug("DoH çözümleme hatası ({0}): {1}", host, ex.Message); }
                }
            }
            else
            {
                try { ips = SystemLookup(host); }
                catch { ips = new IPAddress[0]; }
            }

            if (ForceDohFirst)
            {
                if (ips.Length > 0) source = "DoH";
                else ips = RemoveLoopback(SystemLookupSafe(host));   // kendimize bağlanmayı önle
            }
            else if (PreferDoh)
            {
                if (ips.Length > 0)
                {
                    source = "DoH";
                }
                else
                {
                    // DoH erişilemedi: sistem DNS'ine düş (zehirli olabilir ama başka yol yok)
                    ips = RemoveLoopback(SystemLookupSafe(host));
                    source = "sistem DNS";
                }
            }
            else if (ips.Length == 0 && DohFallbackEnabled)
            {
                try
                {
                    IPAddress[] doh = Doh.Resolve(host);
                    if (doh.Length > 0)
                    {
                        ips = Filter(doh);
                        source = "DoH";
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("DoH çözümleme hatası ({0}): {1}", host, ex.Message);
                }
            }

            if (ips.Length > 0)
            {
                lock (Sync)
                {
                    if (Cache.Count >= CacheMaxEntries) Cache.Clear();
                    Cache[host] = new KeyValuePair<IPAddress[], DateTime>(
                        ips, DateTime.UtcNow.AddSeconds(CacheTtlSeconds));
                }
            }
            return ips;
        }

        /// <summary>Windows çözümleyicisi (sistem DNS) ile ad çözümleme.</summary>
        private static IPAddress[] SystemLookup(string host)
        {
            IPAddress[] raw;
            try { raw = Dns.GetHostAddresses(host); }
            catch { raw = new IPAddress[0]; }
            if (DnsServer.HasBlockAddress(RemoveLoopback(raw))) return new IPAddress[0];   // ISP engel yanıtı
            return Filter(raw);
        }

        private static IPAddress[] SystemLookupSafe(string host)
        {
            try { return SystemLookup(host); }
            catch { return new IPAddress[0]; }
        }

        private static IPAddress[] Filter(IPAddress[] input)
        {
            if (input == null) return new IPAddress[0];
            List<IPAddress> v4 = new List<IPAddress>();
            List<IPAddress> v6 = new List<IPAddress>();
            foreach (IPAddress a in input)
            {
                if (a == null) continue;
                if (a.IsIPv6LinkLocal || a.IsIPv6Multicast) continue;
                if (a.AddressFamily == AddressFamily.InterNetworkV6) v6.Add(a);
                else if (a.AddressFamily == AddressFamily.InterNetwork) v4.Add(a);
            }
            List<IPAddress> result = new List<IPAddress>();
            if (PreferIpv4)
            {
                result.AddRange(v4);
                result.AddRange(v6);
            }
            else
            {
                result.AddRange(v6);
                result.AddRange(v4);
            }
            return result.ToArray();
        }

        /// <summary>Loopback adresleri ayıklar (kendine bağlanma / döngü önleme).</summary>
        private static IPAddress[] RemoveLoopback(IPAddress[] input)
        {
            if (input == null) return new IPAddress[0];

            List<IPAddress> result = new List<IPAddress>();
            foreach (IPAddress address in input)
                if (address != null && !IPAddress.IsLoopback(address)) result.Add(address);

            return result.ToArray();
        }

        /// <summary>Zaman aşımlı TCP bağlantısı kurar; başarısızsa istisna fırlatır.</summary>
        private static readonly Dictionary<string, int> RoundRobin =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly object RoundRobinLock = new object();

        public static TcpClient Connect(string host, int port)
        {
            string source;
            IPAddress[] ips = Resolve(host, out source);
            if (ips.Length == 0)
                throw new SocketException((int)SocketError.HostNotFound);

            Exception last = null;
            int tries = 0;

            // CDN uçlarını sırayla dene (hep ilk IP'ye yüklenmeyi önler)
            int startIndex = 0;
            lock (RoundRobinLock)
            {
                int next;
                if (RoundRobin.TryGetValue(host, out next)) startIndex = next % ips.Length;
                else if (RoundRobin.Count >= CacheMaxEntries) RoundRobin.Clear();
                RoundRobin[host] = (startIndex + 1) % Math.Max(1, ips.Length);
            }

            for (int k = 0; k < ips.Length; k++)
            {
                IPAddress addr = ips[(startIndex + k) % ips.Length];
                if (tries >= 3) break;              // en kötü durum ~15 sn (eskiden 32 sn)
                tries++;
                TcpClient client = null;
                try
                {
                    client = new TcpClient(addr.AddressFamily);
                    client.NoDelay = true;
                    IAsyncResult ar = client.BeginConnect(addr, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(ConnectTimeoutMs))
                    {
                        try { client.Close(); } catch { }
                        last = new TimeoutException(string.Format("Zaman aşımı: {0}:{1}", addr, port));
                        continue;
                    }
                    client.EndConnect(ar);
                    DisableInheritance(client.Client);
                    Log.Debug("{0}:{1} -> {2} ({3})", host, port, addr, source);
                    return client;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (client != null) { try { client.Close(); } catch { } }
                }
            }

            Forget(host);       // ölü adres önbellekte kalıp dakikalarca yeniden denenmesin
            if (last != null) throw last;
            throw new SocketException((int)SocketError.HostUnreachable);
        }
        /// <summary>Belirtilen port dinleniyor mu? (kısa zaman aşımlı bağlantı denemesi)</summary>
        public static bool PortIsOpen(string host, int port, int timeoutMs)
        {
            // Yerel adreste bağlantı denemesi yerine dinleyici tablosuna bak: Windows kapalı
            // loopback portuna SYN'i tekrar tekrar gönderdiği için deneme tam zaman aşımı kadar
            // sürüyordu (5 port × 400 ms = açılışta ~2 sn, korumada ~2-3 sn daha).
            if (host == "127.0.0.1" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (IPEndPoint ep in System.Net.NetworkInformation.IPGlobalProperties
                                 .GetIPGlobalProperties().GetActiveTcpListeners())
                    {
                        if (ep.Port != port) continue;
                        IPAddress a = ep.Address;
                        if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        if (a.Equals(IPAddress.Any) || IPAddress.IsLoopback(a)) return true;
                    }
                    return false;
                }
                catch { }   // tablo okunamazsa eski yönteme düş
            }

            try
            {
                using (TcpClient client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
