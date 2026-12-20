using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Genel mod için yerel DNS sunucusu.
    /// Genel alan adları 127.0.0.1 olarak yanıtlanır; böylece bağlantı yerel şeffaf
    /// tünele düşer ve SNI parçalama uygulanır. Yerel/özel adlar, ARPA ve
    /// A/AAAA dışı türler gerçek DNS sunucusuna iletilir.
    /// </summary>
    public sealed class DnsServer
    {
        public const string HijackTarget = "127.0.0.1";

        /// <summary>Sunucunun kendisi tarafından yanıtlanan canlılık sondası adı.</summary>
        public const string ProbeName = "engelasici-probe.invalid";

        private readonly int _port;
        private readonly bool _hijack;
        private readonly IPAddress _bind;
        private readonly IPAddress _hijackIp;
        private UdpClient _udp;
        private UdpClient _udp6;
        private TcpListener _tcp;
        private Thread _udpThread;
        private Thread _udp6Thread;
        private Thread _tcpThread;
        private volatile bool _running;

        private int _total;
        private int _hijacked;
        private int _forwarded;

        public DnsServer(int port, bool hijack)
            : this(IPAddress.Loopback, IPAddress.Loopback, port, hijack)
        {
        }

        public DnsServer(IPAddress bindAddress, IPAddress hijackTarget, int port, bool hijack)
        {
            _bind = bindAddress;
            _hijackIp = hijackTarget;
            _port = port;
            _hijack = hijack;
        }

        public int Port { get { return _port; } }
        /// <summary>Diğer loopback ailesi de dinleniyor mu? (DNS listesine eklenebilir)</summary>
        public bool SecondaryListenerActive { get { return _udp6 != null; } }
        public int TotalQueries { get { return _total; } }
        public int HijackedQueries { get { return _hijacked; } }
        public int ForwardedQueries { get { return _forwarded; } }

        // Son yönlendirilen (hijack edilen) alan adları. HTTP/1.0 gibi "Host" başlığı
        // olmayan isteklerde (ör. Ookla Speedtest :8080) tünelin hedefi bulması için ipucu.
        private readonly Queue<string> _recentHosts = new Queue<string>();
        private readonly object _recentLock = new object();

        public void RememberHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return;
            lock (_recentLock)
            {
                _recentHosts.Enqueue(host);
                while (_recentHosts.Count > 32) _recentHosts.Dequeue();
            }
        }

        /// <summary>En son yönlendirilen alan adını verir ve kuyruktan çıkarır.</summary>
        public string TakeRecentHost()
        {
            lock (_recentLock)
            {
                if (_recentHosts.Count == 0) return null;
                return _recentHosts.Dequeue();
            }
        }

        private static readonly string[] BypassSuffixes = new string[]
        {
            ".local", ".localdomain", ".lan", ".home", ".internal", ".test", ".invalid",
            ".example", ".onion", ".arpa", ".localhost"
        };

        private static readonly string[] BypassExact = new string[]
        {
            "localhost", "localhost.localdomain", "wpad",
            "www.msftconnecttest.com", "www.msftncsi.com", "dns.msftncsi.com"
        };

        public void Start()
        {
            bool ipv4 = _bind.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

            // İletilen sorgular ve ön çözümlemeler iş havuzunda bloklayan G/Ç yapar; havuzun
            // yavaş büyümesi (iş parçacığı başına ~500 ms) DNS gecikmesine dönüşmesin.
            int minWorker, minIo;
            ThreadPool.GetMinThreads(out minWorker, out minIo);
            if (minWorker < 64) ThreadPool.SetMinThreads(64, Math.Max(minIo, 16));

            _udp = new UdpClient(new IPEndPoint(_bind, _port));
            NetUtil.DisableInheritance(_udp.Client);
            DisableUdpConnReset(_udp);
            _running = true;

            _udpThread = new Thread(delegate() { UdpLoop(_udp); });
            _udpThread.IsBackground = true;
            _udpThread.Name = "EngelAsici-DnsUdp";
            _udpThread.Start();

            // Diğer loopback ailesi de boşsa onu da dinle (istemciler ikisini de deneyebilir)
            try
            {
                IPAddress other = ipv4 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                _udp6 = new UdpClient(new IPEndPoint(other, _port));
                NetUtil.DisableInheritance(_udp6.Client);
                DisableUdpConnReset(_udp6);
                _udp6Thread = new Thread(delegate() { UdpLoop(_udp6); });
                _udp6Thread.IsBackground = true;
                _udp6Thread.Name = "EngelAsici-DnsUdp2";
                _udp6Thread.Start();
            }
            catch (Exception ex)
            {
                Log.Debug("İkinci DNS dinleyicisi açılamadı: {0}", ex.Message);
                _udp6 = null;
            }

            try
            {
                _tcp = new TcpListener(_bind, _port);
                _tcp.Start(32);
                NetUtil.DisableInheritance(_tcp.Server);
                _tcpThread = new Thread(TcpLoop);
                _tcpThread.IsBackground = true;
                _tcpThread.Name = "EngelAsici-DnsTcp";
                _tcpThread.Start();
            }
            catch (Exception ex)
            {
                Log.Debug("DNS TCP dinleyicisi açılamadı: {0}", ex.Message);
                _tcp = null;
            }

            Log.Info("DNS sunucusu dinliyor: {0}:{1}{2}  (yönlendirme: {3})",
                _bind, _port,
                _udp6 != null ? " + diğer loopback ailesi" : "",
                _hijack ? "açık" : "kapalı");
        }

        public void Stop()
        {
            _running = false;
            try { if (_udp != null) _udp.Close(); } catch { }
            try { if (_udp6 != null) _udp6.Close(); } catch { }
            try { if (_tcp != null) _tcp.Stop(); } catch { }
            Log.Info("DNS sunucusu durdu. Sorgu: {0}, yönlendirilen: {1}, iletilen: {2}",
                _total, _hijacked, _forwarded);
        }

        /// <summary>Sunucunun gerçekten yanıt verdiğini doğrular (bağlandığı adres üzerinden).</summary>
        public bool SelfTest()
        {
            try
            {
                byte[] query = BuildQuery(ProbeName, 1);    // dış ağa bağımlı olmadan doğrula
                bool ipv6 = _bind.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;

                using (UdpClient client = new UdpClient(
                    new IPEndPoint(ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0)))
                {
                    client.Client.ReceiveTimeout = 2500;
                    client.Send(query, query.Length, new IPEndPoint(_bind, _port));

                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] response = client.Receive(ref remote);
                    return response != null && response.Length > 12;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("DNS öz testi başarısız: {0}", ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------ döngüler

        private void UdpLoop(UdpClient client)
        {
            while (_running)
            {
                byte[] data;
                IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    data = client.Receive(ref remote);
                }
                catch
                {
                    if (!_running) return;
                    continue;
                }

                // Hızlı yol (yönlendirme, yerel PTR, önbellek) bu iş parçacığında anında yanıtlanır.
                // Yavaş yol (gerçek DNS'e/DoH'a iletme, saniyeler sürebilir) iş havuzunda çalışır:
                // eskiden TEK iş parçacığında sırayla işlendiği için yavaş bir PTR/SRV sorgusu
                // arkasındaki TÜM DNS sorgularını donduruyordu.
                bool needsForward;
                byte[] response = AnswerFast(data, data.Length, out needsForward);
                if (needsForward)
                {
                    byte[] q = data;
                    IPEndPoint r = remote;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        byte[] fwd = ForwardCached(q, q.Length);
                        if (fwd == null || !_running) return;
                        try { client.Send(fwd, fwd.Length, r); } catch { }
                    });
                    continue;
                }

                if (response == null) continue;
                try { client.Send(response, response.Length, remote); }
                catch { }
            }
        }

        /// <summary>UDP soketinde ICMP "port ulaşılamaz" sonrası Receive'in hata vermesini kapatır.</summary>
        private static void DisableUdpConnReset(UdpClient client)
        {
            try
            {
                const int SIO_UDP_CONNRESET = -1744830452;
                client.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch { }
        }

        private void TcpLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _tcp.AcceptTcpClient(); }
                catch { if (!_running) return; continue; }

                Thread t = new Thread(delegate()
                {
                    try
                    {
                        client.NoDelay = true;
                        NetworkStream ns = client.GetStream();
                        ns.ReadTimeout = 5000;

                        while (_running)
                        {
                            int hi = ns.ReadByte();
                            int lo = ns.ReadByte();
                            if (hi < 0 || lo < 0) break;

                            int len = (hi << 8) | lo;
                            if (len <= 0 || len > 4096) break;

                            byte[] query = new byte[len];
                            int off = 0;
                            while (off < len)
                            {
                                int n = ns.Read(query, off, len - off);
                                if (n <= 0) break;
                                off += n;
                            }
                            if (off < len) break;

                            bool needsForward;
                            byte[] response = AnswerFast(query, query.Length, out needsForward);
                            if (needsForward) response = ForwardCached(query, query.Length);
                            if (response == null) break;

                            byte[] lenBytes = new byte[]
                            {
                                (byte)((response.Length >> 8) & 0xFF),
                                (byte)(response.Length & 0xFF)
                            };
                            ns.Write(lenBytes, 0, 2);
                            ns.Write(response, 0, response.Length);
                            ns.Flush();
                        }
                    }
                    catch { }
                    finally { try { client.Close(); } catch { } }
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        // ------------------------------------------------------------ sorgu işleme

        // ------------------------------------------------------------ seçici yönlendirme

        /// <summary>true: tüm adlar tünele yönlendirilir (test/eski davranış). false: yalnızca listedekiler.</summary>
        public bool HijackAll = true;

        private string[] _hijackSuffixes = new string[0];

        /// <summary>Tünele yönlendirilecek alan adları (alt alan adları dahil).</summary>
        public void SetHijackDomains(IEnumerable<string> domains)
        {
            List<string> list = new List<string>();
            if (domains != null)
            {
                foreach (string d in domains)
                {
                    if (string.IsNullOrEmpty(d)) continue;
                    string v = d.Trim().TrimEnd('.').ToLowerInvariant();
                    if (v.StartsWith("*.")) v = v.Substring(2);
                    if (v.StartsWith(".")) v = v.Substring(1);
                    if (v.Length > 0 && !list.Contains(v)) list.Add(v);
                }
            }
            _hijackSuffixes = list.ToArray();
        }

        /// <summary>Bu ad tünele yönlendirilmeli mi?</summary>
        public bool ShouldHijack(string name)
        {
            if (HijackAll) return true;
            string lower = name.ToLowerInvariant().TrimEnd('.');
            foreach (string suffix in _hijackSuffixes)
            {
                if (lower == suffix) return true;
                if (lower.Length > suffix.Length && lower.EndsWith(suffix, StringComparison.Ordinal) &&
                    lower[lower.Length - suffix.Length - 1] == '.')
                    return true;
            }
            return false;
        }

        /// <summary>Hem hızlı hem yavaş yol (TCP ve testler için).</summary>
        private byte[] HandleQuery(byte[] query, int length)
        {
            bool needsForward;
            byte[] response = AnswerFast(query, length, out needsForward);
            return needsForward ? ForwardCached(query, length) : response;
        }

        /// <summary>
        /// Yerelde anında yanıtlanabilen sorguları yanıtlar. Gerçek DNS'e iletilmesi
        /// gerekiyorsa null döner ve <paramref name="needsForward"/> = true olur.
        /// </summary>
        private byte[] AnswerFast(byte[] query, int length, out bool needsForward)
        {
            needsForward = false;
            if (query == null || length < 12) return null;
            Interlocked.Increment(ref _total);

            // Yanıt (QR=1) paketlerini yok say
            if ((query[2] & 0x80) != 0) return null;

            int questionCount = (query[4] << 8) | query[5];
            if (questionCount < 1) return BuildError(query, 1);          // FORMERR

            int offset = 12;
            string name = ReadName(query, length, ref offset);
            if (name == null || offset + 4 > length) return BuildError(query, 1);

            int qtype = (query[offset] << 8) | query[offset + 1];
            int qclass = (query[offset + 2] << 8) | query[offset + 3];
            int questionEnd = offset + 4;

            // 0) Canlılık sondası: HER ZAMAN yerelde yanıtla. (Eskiden ".invalid" diye dışarı
            //    iletiliyor, NXDOMAIN dönüyor ve çalışan sunucu "ölü" sanılıyordu.)
            if (string.Equals(name, ProbeName, StringComparison.OrdinalIgnoreCase))
                return BuildAddressResponse(query, questionEnd, 1, IPAddress.Loopback.GetAddressBytes());

            // 1a) Loopback PTR sorguları: yerelde yanıtla (anında; dış DNS'e sormaya gerek yok)
            if (qtype == 12 && (name.EndsWith(".in-addr.arpa", StringComparison.OrdinalIgnoreCase) ||
                                name.EndsWith(".ip6.arpa", StringComparison.OrdinalIgnoreCase)))
            {
                string host = LocalPtrAnswer(name);
                if (host != null)
                {
                    Interlocked.Increment(ref _hijacked);
                    return BuildNameResponse(query, questionEnd, 12, host);
                }
            }

            // 1) Yerel/özel adlar, ARPA, yönlendirme kapalı, IN dışı sınıf ya da listede
            //    olmayan ad → gerçek DNS'e (yerel olmayanlarda önce DoH) ilet
            if (IsBypassName(name) || !_hijack || qclass != 1 || !ShouldHijack(name))
            {
                Interlocked.Increment(ref _forwarded);
                needsForward = true;
                return null;
            }

            bool hijackV6 = _hijackIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;

            switch (qtype)
            {
                case 1:   // A
                    Interlocked.Increment(ref _hijacked);
                    RememberHost(name);
                    if (!hijackV6) PrefetchBest(name);        // bağlantı gelmeden gerçek IP hazır olsun
                    Log.Debug("DNS yönlendirildi: {0} (A -> {1})", name, hijackV6 ? "-" : _hijackIp.ToString());
                    return hijackV6
                        ? BuildEmpty(query, questionEnd, 0)
                        : BuildAddressResponse(query, questionEnd, 1, _hijackIp.GetAddressBytes());

                case 28:  // AAAA
                    Interlocked.Increment(ref _hijacked);
                    Log.Debug("DNS yönlendirildi: {0} (AAAA -> {1})", name, hijackV6 ? _hijackIp.ToString() : "-");
                    return hijackV6
                        ? BuildAddressResponse(query, questionEnd, 28, _hijackIp.GetAddressBytes())
                        : BuildEmpty(query, questionEnd, 0);

                case 64:  // SVCB
                case 65:  // HTTPS (HTTP/3 ipuçlarını engelle)
                    Interlocked.Increment(ref _hijacked);
                    return BuildEmpty(query, questionEnd, 0);

                default:
                    Interlocked.Increment(ref _forwarded);
                    needsForward = true;
                    return null;
            }
        }

        // ------------------------------------------------------------ iletilen yanıt önbelleği

        private sealed class CachedAnswer
        {
            public byte[] Response;
            public DateTime Expires;
        }

        private static readonly Dictionary<string, CachedAnswer> AnswerCache =
            new Dictionary<string, CachedAnswer>(StringComparer.Ordinal);
        private static readonly object AnswerLock = new object();

        /// <summary>
        /// Forward + TTL'e uyan önbellek. Yönlendirilmeyen tüm adlar buradan geçtiği için
        /// her sorguda DoH'a gitmek gecikme yaratırdı.
        /// </summary>
        private static byte[] ForwardCached(byte[] query, int length)
        {
            string key = CacheKey(query, length);
            if (key != null)
            {
                lock (AnswerLock)
                {
                    CachedAnswer hit;
                    if (AnswerCache.TryGetValue(key, out hit))
                    {
                        if (hit.Expires > DateTime.UtcNow)
                        {
                            byte[] copy = (byte[])hit.Response.Clone();
                            copy[0] = query[0];               // istemcinin sorgu kimliği
                            copy[1] = query[1];
                            return copy;
                        }
                        AnswerCache.Remove(key);
                    }
                }
            }

            byte[] response = Forward(query, length);

            if (key != null && response != null && response.Length >= 12)
            {
                int rcode = response[3] & 0x0F;
                int ttl = rcode == 3 ? 30                     // NXDOMAIN: kısa
                        : rcode == 0 ? MinAnswerTtl(response)
                        : -1;                                 // SERVFAIL vb.: önbelleğe alma
                if (ttl > 0)
                {
                    lock (AnswerLock)
                    {
                        if (AnswerCache.Count > 4096) AnswerCache.Clear();
                        AnswerCache[key] = new CachedAnswer
                        {
                            Response = (byte[])response.Clone(),
                            Expires = DateTime.UtcNow.AddSeconds(ttl)
                        };
                    }
                }
            }
            return response;
        }

        /// <summary>Soru bölümünden (ad + tür + sınıf) önbellek anahtarı.</summary>
        private static string CacheKey(byte[] query, int length)
        {
            try
            {
                int off = 12;
                string name = ReadName(query, length, ref off);
                if (name == null || off + 4 > length) return null;
                int qtype = (query[off] << 8) | query[off + 1];
                int qclass = (query[off + 2] << 8) | query[off + 3];
                return name.ToLowerInvariant() + "|" + qtype + "|" + qclass;
            }
            catch { return null; }
        }

        /// <summary>Yanıt kayıtlarının en küçük TTL'i (10–300 sn arasına sıkıştırılır).</summary>
        private static int MinAnswerTtl(byte[] r)
        {
            int min = 300;
            try
            {
                int qd = (r[4] << 8) | r[5];
                int an = (r[6] << 8) | r[7];
                int off = 12;
                for (int i = 0; i < qd && off < r.Length; i++) { SkipName(r, ref off); off += 4; }
                if (an == 0) return 30;                       // NODATA
                for (int i = 0; i < an && off + 10 <= r.Length; i++)
                {
                    SkipName(r, ref off);
                    if (off + 10 > r.Length) break;
                    long ttl = ((long)r[off + 4] << 24) | ((long)r[off + 5] << 16) | ((long)r[off + 6] << 8) | r[off + 7];
                    int rdlen = (r[off + 8] << 8) | r[off + 9];
                    if (ttl < min) min = (int)ttl;
                    off += 10 + rdlen;
                }
            }
            catch { return 30; }
            return Math.Max(10, min);
        }

        private static bool IsBypassName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;

            string lower = name.ToLowerInvariant().TrimEnd('.');

            foreach (string exact in BypassExact)
                if (lower == exact) return true;

            if (lower.IndexOf('.') < 0) return true;          // tek etiketli ad (ör. "intranet")

            foreach (string suffix in BypassSuffixes)
                if (lower.EndsWith(suffix, StringComparison.Ordinal)) return true;

            return false;
        }

        /// <summary>DNS adını (sıkıştırma işaretçileri dahil) çözer.</summary>
        private static string ReadName(byte[] buffer, int length, ref int offset)
        {
            StringBuilder sb = new StringBuilder();
            int pos = offset;
            int jumps = 0;

            while (pos < length && jumps < 32)
            {
                int len = buffer[pos];

                if (len == 0)
                {
                    offset = pos + 1;
                    return sb.Length == 0 ? string.Empty : sb.ToString();
                }

                if ((len & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= length) return null;
                    int pointer = ((len & 0x3F) << 8) | buffer[pos + 1];
                    if (pointer >= length) return null;
                    if (sb.Length == 0) offset = pos + 2;    // ilk atlama: gerçek son
                    pos = pointer;
                    jumps++;
                    continue;
                }

                pos++;
                if (pos + len > length) return null;
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(buffer, pos, len));
                pos += len;
            }

            return null;
        }

        // ------------------------------------------------------------ yanıt üretimi

        private static readonly string[] FallbackUpstreams = new string[] { "1.1.1.1", "8.8.8.8", "9.9.9.9" };
        private static string _lastGoodUpstream;

        // ISP cevabı önbelleği: modem DNS'i yavaş/kararsız; her bağlantıda sormayalım
        private static readonly Dictionary<string, KeyValuePair<IPAddress[], DateTime>> BestCache =
            new Dictionary<string, KeyValuePair<IPAddress[], DateTime>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object BestLock = new object();

        private static DateTime _ispDownUntil = DateTime.MinValue;

        /// <summary>
        /// En iyi IP: ISP DNS'i CDN için en yakın edge'i verir; zehirliyse/erişilemezse DoH.
        /// ISP DNS yanıt vermezse 10 sn hiç sorulmaz (bağlantılar beklemesin).
        /// </summary>
        public static IPAddress[] ResolveBest(string host)
        {
            lock (BestLock)
            {
                KeyValuePair<IPAddress[], DateTime> cached;
                if (BestCache.TryGetValue(host, out cached) && cached.Value > DateTime.UtcNow)
                    return cached.Key;
            }

            // DoH'u ISP sorgusuyla PARALEL başlat: ISP zehirli/yavaşsa DoH sonucu hazır olur
            // (eskiden sıralıydı → engelli sitelerde her bağlantı ~1 sn bekliyordu).
            Doh.Prefetch(host);

            IPAddress[] isp = null;

            if (DateTime.UtcNow >= _ispDownUntil)
            {
                isp = ResolveUpstream(host, 900);          // kısa süre: bağlantı beklemesin

                // Boş yanıt ("kayıt yok") modemin bozuk olduğunu göstermez; null = yanıt gelmedi
                if (isp == null)
                {
                    // Modem DNS'i yanıt vermedi → 10 sn DoH kullan (uzun süre kapatma: CDN edge bozulur)
                    _ispDownUntil = DateTime.UtcNow.AddSeconds(10);
                    Log.Debug("ISP DNS yanıt vermedi; 10 sn DoH kullanılacak.");
                }
                else
                {
                    _ispDownUntil = DateTime.MinValue;      // başarılıysa hemen geri aç
                }
            }

            IPAddress[] result;
            if (isp != null && isp.Length > 0 && !LooksPoisoned(isp))
            {
                result = isp;
            }
            else
            {
                IPAddress[] doh = Doh.ResolveCached(host);
                // ISP'nin engel adresi ASLA kullanılmaz ve önbelleğe alınmaz: eskiden DoH bir an
                // yanıt vermeyince sahte IP 5 dk saklanıyor, Discord o süre boyunca bağlanamıyordu.
                result = (doh != null && doh.Length > 0) ? doh
                       : (isp != null && !HasBlockAddress(isp) ? isp : new IPAddress[0]);

                // Hiçbiri olmadıysa kısa bir bekleme sonrası bir kez daha dene
                // (arka plandaki prefetch tamamlanmış olabilir) → bağlantı hemen düşmesin
                if (result == null || result.Length == 0)
                {
                    try { System.Threading.Thread.Sleep(250); } catch { }
                    IPAddress[] retry = Doh.ResolveCached(host);
                    if (retry != null && retry.Length > 0) result = retry;
                }
            }

            if (result != null && result.Length > 0)
            {
                lock (BestLock)
                {
                    BestCache[host] = new KeyValuePair<IPAddress[], DateTime>(result, DateTime.UtcNow.AddMinutes(5));
                    if (BestCache.Count > 2048) BestCache.Clear();
                }
            }
            // NEGATİF önbellek YOK: "çözülemedi" geçici olabilir (DoH blokajı, modem hatası).
            // Yanlışlıkla "yok" demek tüm uygulamayı kilitler; DoH'nin kendi negatif önbelleği yeterli.

            return result ?? new IPAddress[0];
        }

        /// <summary>Arka planda en iyi IP'yi hazırlar (DNS yönlendirmesi yapılırken çağrılır).</summary>
        public static void PrefetchBest(string host)
        {
            if (string.IsNullOrEmpty(host)) return;

            lock (BestLock)
            {
                KeyValuePair<IPAddress[], DateTime> cached;
                if (BestCache.TryGetValue(host, out cached) && cached.Value > DateTime.UtcNow) return;
                if (_prefetching.Contains(host)) return;
                if (_prefetching.Count > 512) _prefetching.Clear();
                _prefetching.Add(host);
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try { ResolveBest(host); }
                catch { }
                finally { lock (BestLock) { _prefetching.Remove(host); } }
            });
        }

        /// <summary>Çözümleme önbelleklerini boşaltır (koruma açılıp kapanırken, ağ değişince).</summary>
        public static void ClearCaches()
        {
            lock (BestLock) BestCache.Clear();
            lock (AnswerLock) AnswerCache.Clear();
            _ispDownUntil = DateTime.MinValue;
        }

        /// <summary>Tek adın kaydını unutur (bağlanılamayan adres yeniden çözülsün).</summary>
        public static void Forget(string host)
        {
            lock (BestLock) BestCache.Remove(host);
            Doh.Forget(host);
        }

        /// <summary>Kesin engel/geçersiz adres var mı? (özel ağ adresleri buna dahil değil)</summary>
        public static bool HasBlockAddress(IPAddress[] ips)
        {
            if (ips == null) return false;
            foreach (IPAddress ip in ips)
            {
                if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 0 || b[0] == 127) return true;
                if (b[0] == 195 && b[1] == 175 && b[2] == 254) return true;   // TTNet engel sayfası
            }
            return false;
        }

        private static readonly HashSet<string> _prefetching =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>ISP engel/zehir adresi mi?</summary>
        private static bool LooksPoisoned(IPAddress[] ips)
        {
            foreach (IPAddress ip in ips)
            {
                if (ip == null) continue;
                if (IPAddress.IsLoopback(ip)) return true;

                byte[] b = ip.GetAddressBytes();
                if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
                if (b[0] == 0 || b[0] == 127) return true;
                if (b[0] == 195 && b[1] == 175 && b[2] == 254) return true;   // TTNet engel sayfası
                // Genel bir ad özel ağa çözülüyorsa (ISP yönlendirme sayfası) DoH'a güven
                if (b[0] == 10) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            }
            return false;
        }

        /// <summary>Upstream (modem/ISP) DNS'ten A kaydı ister. Yanıt gelmezse null, kayıt yoksa boş.</summary>
        public static IPAddress[] ResolveUpstream(string host, int timeoutMs)
        {
            string upstream = DnsSetup.GetUpstreamServer();
            if (string.IsNullOrEmpty(upstream)) return new IPAddress[0];

            IPAddress server;
            if (!IPAddress.TryParse(upstream, out server)) return new IPAddress[0];

            byte[] query = BuildQuery(host, 1);
            try
            {
                using (UdpClient client = new UdpClient())
                {
                    client.Client.ReceiveTimeout = timeoutMs;
                    client.Send(query, query.Length, new IPEndPoint(server, 53));

                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] response = client.Receive(ref remote);

                    // Yalnızca sorduğumuz sunucudan ve aynı kimlikle gelen yanıtı kabul et
                    if (response == null || response.Length < 12 || !remote.Address.Equals(server) ||
                        response[0] != query[0] || response[1] != query[1])
                        return new IPAddress[0];
                    return ParseAnswers(response, 1);
                }
            }
            catch { return null; }
        }

        private static IPAddress[] ParseAnswers(byte[] response, int qtype)
        {
            List<IPAddress> ips = new List<IPAddress>();
            if (response == null || response.Length < 12) return ips.ToArray();

            int qd = (response[4] << 8) | response[5];
            int an = (response[6] << 8) | response[7];
            int offset = 12;

            for (int i = 0; i < qd && offset < response.Length; i++)
            {
                SkipName(response, ref offset);
                offset += 4;
            }

            for (int i = 0; i < an && offset + 10 <= response.Length; i++)
            {
                SkipName(response, ref offset);
                if (offset + 10 > response.Length) break;

                int type = (response[offset] << 8) | response[offset + 1];
                int rdlen = (response[offset + 8] << 8) | response[offset + 9];
                offset += 10;

                if (type == qtype && rdlen == 4 && offset + 4 <= response.Length)
                    ips.Add(new IPAddress(new byte[] { response[offset], response[offset + 1],
                                                       response[offset + 2], response[offset + 3] }));
                offset += rdlen;
            }

            return ips.ToArray();
        }

        private static void SkipName(byte[] buffer, ref int offset)
        {
            while (offset < buffer.Length)
            {
                int len = buffer[offset];
                if (len == 0) { offset++; return; }
                if ((len & 0xC0) == 0xC0) { offset += 2; return; }
                offset += 1 + len;
            }
        }

        private static bool IsLocalOnlyName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.ToLowerInvariant().TrimEnd('.');
            if (lower.IndexOf('.') < 0) return true;                 // tek etiket
            if (lower.EndsWith(".local")) return true;
            if (lower.EndsWith(".lan")) return true;
            if (lower.EndsWith(".home")) return true;
            if (lower.EndsWith(".internal")) return true;
            if (lower.EndsWith(".localhost")) return true;
            return false;
        }

        private static string LocalPtrAnswer(string arpaName)
        {
            string[] labels = arpaName.Split(new char[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (labels.Length < 2) return null;

            if (arpaName.EndsWith(".in-addr.arpa", StringComparison.OrdinalIgnoreCase))
            {
                // 1.0.0.127.in-addr.arpa -> 127.0.0.1 (etiket sırası terstir; 127 sondadır)
                if (labels.Length < 6) return null;
                string first = labels[labels.Length - 3];
                return first == "127" ? "localhost" : null;
            }

            // IPv6: ::1 → 1.0.0.0...ip6.arpa
            string hex = string.Concat(labels[0], labels[1], labels[2], labels[3]).ToLowerInvariant();
            if (hex.Trim('0') == "1") return "localhost";
            return null;
        }

        /// <summary>Gerçek DNS'e iletir: yerel olmayan adlarda önce DoH (tel formatı), sonra UDP 53.</summary>
        private static byte[] Forward(byte[] query, int length)
        {
            string name = string.Empty;
            try
            {
                int off = 12;
                name = ReadName(query, length, ref off) ?? string.Empty;
            }
            catch { }

            List<string> upstreams = new List<string>();

            // ISP'nin DNS'i TXT/SRV/PTR sorgularına BOŞ cevap verebiliyor (müdahale).
            // Bu yüzden yerel olmayan adlarda ÖNCE DoH (tel formatı) kullanılır.
            bool localOnly = IsLocalOnlyName(name);

            if (!localOnly)
            {
                byte[] wireFirst = null;
                try { wireFirst = Doh.ResolveWire(query); }
                catch (Exception ex) { Log.Debug("DoH tel formatı hatası: {0}", ex.Message); }
                if (wireFirst != null) return wireFirst;
            }

            // Yerel adlarda (.local vb.) SADECE modem/servis sağlayıcı DNS'i sorulur;
            // genel DNS'ler (1.1.1.1) bu adları NXDOMAIN yapar.
            if (!localOnly && !string.IsNullOrEmpty(_lastGoodUpstream)) upstreams.Add(_lastGoodUpstream);

            string primary = DnsSetup.GetUpstreamServer();
            if (!string.IsNullOrEmpty(primary) && !upstreams.Contains(primary)) upstreams.Add(primary);

            if (!localOnly)
            {
                foreach (string fb in FallbackUpstreams)
                    if (!upstreams.Contains(fb)) upstreams.Add(fb);
            }

            foreach (string upstream in upstreams)
            {
                IPAddress upstreamIp;
                if (!IPAddress.TryParse(upstream, out upstreamIp)) continue;

                bool isPrimary = string.Equals(upstream, primary, StringComparison.OrdinalIgnoreCase);

                try
                {
                    using (UdpClient client = new UdpClient())
                    {
                        // Yerel/modem DNS'i bazen yavaş yanıtlar; birincil için daha uzun bekle
                        client.Client.ReceiveTimeout = isPrimary ? 2500 : 1500;
                        IPEndPoint target = new IPEndPoint(upstreamIp, 53);
                        client.Send(query, length, target);

                        IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                        byte[] response = client.Receive(ref remote);
                        if (response != null && response.Length > 12)
                        {
                            if (HasBlockAddress(ParseAnswers(response, 1))) continue;   // ISP engel yanıtı
                            _lastGoodUpstream = upstream;
                            return response;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("DNS iletme hatası ({0}): {1}", upstream, ex.Message);
                }
            }

            // UDP 53 engelliyse (ISP) DoH tel formatı ile dene: tüm kayıt tipleri çalışır
            byte[] wire = null;
            try { wire = Doh.ResolveWire(query); }
            catch (Exception ex) { Log.Debug("DoH tel formatı hatası: {0}", ex.Message); }

            if (wire != null) return wire;

            return BuildError(query, 2);      // SERVFAIL
        }

        private static readonly Random IdRandom = new Random();

        public static byte[] BuildQuery(string name, int qtype)
        {
            List<byte> bytes = new List<byte>();
            int id;
            lock (IdRandom) id = IdRandom.Next(1, 65535);   // her çağrıda new Random() aynı kimliği üretebilir

            bytes.Add((byte)(id >> 8));
            bytes.Add((byte)(id & 0xFF));
            bytes.Add(0x01); bytes.Add(0x00);       // RD=1
            bytes.Add(0x00); bytes.Add(0x01);       // QDCOUNT
            bytes.Add(0x00); bytes.Add(0x00);       // ANCOUNT
            bytes.Add(0x00); bytes.Add(0x00);       // NSCOUNT
            bytes.Add(0x00); bytes.Add(0x00);       // ARCOUNT

            foreach (string label in name.Split('.'))
            {
                if (label.Length == 0) continue;
                bytes.Add((byte)label.Length);
                bytes.AddRange(Encoding.ASCII.GetBytes(label));
            }
            bytes.Add(0x00);
            bytes.Add((byte)(qtype >> 8));
            bytes.Add((byte)(qtype & 0xFF));
            bytes.Add(0x00); bytes.Add(0x01);       // IN
            return bytes.ToArray();
        }

        /// <summary>A (1) veya AAAA (28) kaydı ile adresi döndürür (127.0.0.1 ya da ::1).</summary>
        private static byte[] BuildAddressResponse(byte[] query, int questionEnd, int qtype, byte[] rdata)
        {
            byte[] response = new byte[questionEnd + 12 + rdata.Length];
            Array.Copy(query, response, questionEnd);

            response[2] = 0x81;                     // QR=1, RD=1
            response[3] = 0x80;                     // RA=1, rcode=0
            response[4] = 0x00; response[5] = 0x01; // QDCOUNT=1
            response[6] = 0x00; response[7] = 0x01; // ANCOUNT=1
            response[8] = 0x00; response[9] = 0x00;
            response[10] = 0x00; response[11] = 0x00;

            int p = questionEnd;
            response[p++] = 0xC0; response[p++] = 0x0C;                     // ad işaretçisi
            response[p++] = 0x00; response[p++] = (byte)qtype;              // type
            response[p++] = 0x00; response[p++] = 0x01;                     // class IN
            response[p++] = 0x00; response[p++] = 0x00;
            response[p++] = 0x00; response[p++] = 0x2D;                     // TTL 45 sn
            response[p++] = (byte)((rdata.Length >> 8) & 0xFF);
            response[p++] = (byte)(rdata.Length & 0xFF);
            Array.Copy(rdata, 0, response, p, rdata.Length);

            return response;
        }

        /// <summary>PTR/CNAME gibi ad taşıyan kayıtlar için yanıt üretir (ör. localhost).</summary>
        private static byte[] BuildNameResponse(byte[] query, int questionEnd, int qtype, string target)
        {
            List<byte> rdata = new List<byte>();
            foreach (string label in target.Split('.'))
            {
                byte[] part = Encoding.ASCII.GetBytes(label);
                rdata.Add((byte)part.Length);
                rdata.AddRange(part);
            }
            rdata.Add(0);

            return BuildAddressResponse(query, questionEnd, qtype, rdata.ToArray());
        }

        /// <summary>Boş (NOERROR, kayıt yok) yanıt: AAAA/SVCB/HTTPS için.</summary>
        private static byte[] BuildEmpty(byte[] query, int questionEnd, int answerCount)
        {
            byte[] response = new byte[questionEnd];
            Array.Copy(query, response, questionEnd);

            response[2] = 0x81;
            response[3] = 0x80;
            response[4] = 0x00; response[5] = 0x01;
            response[6] = 0x00; response[7] = (byte)(answerCount & 0xFF);
            response[8] = 0x00; response[9] = 0x00;
            response[10] = 0x00; response[11] = 0x00;
            return response;
        }

        private static byte[] BuildError(byte[] query, int rcode)
        {
            byte[] response = new byte[12];
            if (query != null && query.Length >= 12) Array.Copy(query, response, 12);

            response[2] = 0x81;
            response[3] = (byte)(0x80 | (rcode & 0x0F));
            for (int i = 4; i < 12; i++) response[i] = 0;
            return response;
        }
    }
}
