using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Şeffaf SNI geçiş tüneli: uygulama 127.0.0.1:443'e bağlanır, burada TLS
    /// ClientHello'dan SNI (ya da HTTP Host) okunur, gerçek IP bulunur ve ilk paket
    /// parçalanarak gerçek sunucuya gönderilir. Şifre çözme (MITM) yapılmaz;
    /// sertifika doğrulaması uçtan uca korunur. Aktarım <see cref="Relay"/> ile yapılır.
    /// </summary>
    public sealed class TransparentTunnel
    {
        private readonly AppConfig _cfg;
        private readonly List<TcpListener> _listeners = new List<TcpListener>();
        private readonly HashSet<TcpClient> _clients = new HashSet<TcpClient>();
        private readonly object _lock = new object();
        private volatile bool _running;

        private readonly Relay.Counters _counters = new Relay.Counters();
        private int _connections;
        private int _failed;

        public TransparentTunnel(AppConfig cfg)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            _cfg = cfg;
        }

        // Aynı alan adı için uyarı fırtınasını önle (60 sn'de bir)
        private static readonly Dictionary<string, DateTime> WarnTimes =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly object WarnLock = new object();

        private static void WarnThrottled(string key, string format, params object[] args)
        {
            lock (WarnLock)
            {
                DateTime last;
                if (WarnTimes.TryGetValue(key, out last) &&
                    (DateTime.UtcNow - last).TotalSeconds < 60) return;
                if (WarnTimes.Count > 1024) WarnTimes.Clear();
                WarnTimes[key] = DateTime.UtcNow;
            }
            Log.Warn(format, args);
        }

        /// <summary>
        /// Tünelin dinleyeceği loopback adresi. 127.0.0.1 portları orphan/kullanımda
        /// ise başka bir loopback adresi kullanılır (DNS yanıtları da buna göre üretilir).
        /// </summary>
        public IPAddress BindAddress = IPAddress.Loopback;

        /// <summary>"Host" başlığı içermeyen isteklerde hedefi bulmak için DNS ipucu kaynağı.</summary>
        public DnsServer DnsHint { get; set; }

        /// <summary>Test amaçlı: dinlenen porttan farklı hedef port (0 = aynı port).</summary>
        public int UpstreamPortOverride { get; set; }

        public bool Running { get { return _running; } }
        public int TotalConnections { get { return Thread.VolatileRead(ref _connections); } }
        public int FragmentedPayloads { get { return Thread.VolatileRead(ref _counters.Fragmented); } }
        public int FailedConnects { get { return Thread.VolatileRead(ref _failed); } }
        public long BytesUp { get { return Interlocked.Read(ref _counters.BytesUp); } }
        public long BytesDown { get { return Interlocked.Read(ref _counters.BytesDown); } }
        public int ActiveConnections { get { lock (_lock) { return _clients.Count; } } }

        public void Start(IList<int> ports)
        {
            if (_running) return;
            _running = true;

            foreach (int port in ports)
            {
                try
                {
                    TcpListener listener = new TcpListener(BindAddress, port);
                    listener.Start(512);
                    NetUtil.DisableInheritance(listener.Server);
                    lock (_lock) _listeners.Add(listener);

                    int captured = port;
                    Thread t = new Thread(delegate() { AcceptLoop(listener, captured); });
                    t.IsBackground = true;
                    t.Name = "EngelAsici-Tunnel" + port;
                    t.Start();

                    Log.Info("Şeffaf tünel dinliyor: {0}:{1}", BindAddress, port);
                }
                catch (Exception ex)
                {
                    Log.Error("Tünel {0} portunda açılamadı: {1}", port, ex.Message);
                }
            }
        }

        public void Stop()
        {
            _running = false;

            TcpListener[] listeners;
            TcpClient[] clients;
            lock (_lock)
            {
                listeners = _listeners.ToArray();
                _listeners.Clear();
                clients = new TcpClient[_clients.Count];
                _clients.CopyTo(clients);
                _clients.Clear();
            }

            foreach (TcpListener listener in listeners)
            {
                try { listener.Stop(); } catch { }
            }
            foreach (TcpClient client in clients)
            {
                try { client.Close(); } catch { }
            }

            Log.Info("Şeffaf tünel durdu. Bağlantı: {0}, parçalanan: {1}", TotalConnections, FragmentedPayloads);
        }

        // ------------------------------------------------------------ hedef seçimi

        private static readonly Dictionary<string, int> RoundRobin =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly object RoundRobinLock = new object();

        /// <summary>
        /// Loopback olmayan adresleri, CDN uçlarına SIRAYLA dağıtılmış şekilde döndürür
        /// (ilki tercih edilen; bağlanamazsa sıradakiler denenir).
        /// </summary>
        private static List<IPAddress> OrderTargets(string host, IPAddress[] addresses)
        {
            List<IPAddress> usable = new List<IPAddress>();
            foreach (IPAddress a in addresses)
            {
                if (a == null || IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any)) continue;   // döngü koruması
                usable.Add(a);
            }
            if (usable.Count <= 1) return usable;

            int start;
            lock (RoundRobinLock)
            {
                if (!RoundRobin.TryGetValue(host, out start))
                {
                    start = 0;
                    if (RoundRobin.Count > 4096) RoundRobin.Clear();
                }
                RoundRobin[host] = (start + 1) % usable.Count;
            }

            List<IPAddress> ordered = new List<IPAddress>(usable.Count);
            for (int i = 0; i < usable.Count; i++) ordered.Add(usable[(start + i) % usable.Count]);
            return ordered;
        }

        /// <summary>Sırayla en fazla 3 adresi dener (tek ölü CDN ucu bağlantıyı düşürmesin).</summary>
        private static TcpClient ConnectAny(List<IPAddress> targets, int port, out Exception last)
        {
            last = null;
            for (int i = 0; i < targets.Count && i < 3; i++)
            {
                try { return NetUtil.Connect(targets[i].ToString(), port); }
                catch (Exception ex) { last = ex; }
            }
            return null;
        }

        // ------------------------------------------------------------ bağlantı işleme

        private void AcceptLoop(TcpListener listener, int listenPort)
        {
            while (_running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (ObjectDisposedException) { return; }
                catch { if (!_running) return; continue; }

                lock (_lock) { _clients.Add(client); }
                Interlocked.Increment(ref _connections);

                try
                {
                    Thread t = new Thread(delegate() { Handle(client, listenPort); });
                    t.IsBackground = true;
                    t.Name = "EngelAsici-TunnelConn";
                    t.Start();
                }
                catch (Exception ex)
                {
                    // Kaynak tükenmesi: bağlantıyı düşür ama döngü ölmesin
                    Log.Debug("Tünel iş parçacığı açılamadı: {0}", ex.Message);
                    lock (_lock) { _clients.Remove(client); }
                    try { client.Close(); } catch { }
                }
            }
        }

        private void Handle(TcpClient client, int listenPort)
        {
            TcpClient upstream = null;

            try
            {
                Relay.Tune(client);

                byte[] first = Relay.ReadFirstPayload(client, 10000, 2500);
                if (first.Length == 0) return;

                ClientHelloInfo hello = TlsFragmenter.Parse(first, first.Length);
                string host = hello.IsClientHello && !string.IsNullOrEmpty(hello.Sni)
                    ? hello.Sni
                    : Relay.ExtractHost(first, first.Length);

                if (string.IsNullOrEmpty(host) && DnsHint != null && Relay.LooksLikeHttp(first))
                {
                    // HTTP/1.0 istekleri "Host" içermeyebilir (ör. Ookla :8080): son yönlendirilen ad
                    host = DnsHint.TakeRecentHost();
                    if (!string.IsNullOrEmpty(host))
                        Log.Debug("Tünel: {0} portunda Host başlığı yok, DNS ipucu: {1}", listenPort, host);
                }

                if (string.IsNullOrEmpty(host))
                {
                    Log.Debug("Tünel: {0} portunda hedef ad bulunamadı ({1} bayt) - kapatıldı",
                        listenPort, first.Length);
                    return;
                }

                IPAddress[] addresses = DnsServer.ResolveBest(host);
                List<IPAddress> targets = OrderTargets(host, addresses);
                if (targets.Count == 0)
                {
                    Interlocked.Increment(ref _failed);
                    if (addresses.Length == 0)
                        WarnThrottled("dns:" + host, "Tünel: {0} için IP bulunamadı", host);
                    else
                        WarnThrottled("loop:" + host, "Tünel: {0} yalnızca loopback'e çözümlendi; döngü önlendi", host);
                    return;
                }

                int port = UpstreamPortOverride > 0 ? UpstreamPortOverride : listenPort;
                Exception error;
                upstream = ConnectAny(targets, port, out error);
                if (upstream == null)
                {
                    Interlocked.Increment(ref _failed);
                    NetUtil.Forget(host);
                    WarnThrottled("conn:" + host, "Tünel: {0}:{1} bağlantısı kurulamadı: {2}",
                        host, port, error != null ? error.Message : "-");
                    return;
                }
                Relay.Tune(upstream);

                // ÖNEMLİ: soket tamponlarını SABİT değerle vermeyin (SO_RCVBUF Windows
                // autotuning'i kapatır ve hızı tampon/RTT ile sınırlar).
                upstream = Adaptive.SendFirst(_cfg, host, first, hello, upstream, delegate
                {
                    Exception ignored;
                    TcpClient again = ConnectAny(targets, port, out ignored);
                    if (again != null) Relay.Tune(again);
                    return again;
                }, _counters, "Tünel " + host);
                if (upstream == null) return;

                // Şifresiz HTTP'de sonraki istekler de Host başlığı taşır → her istekte böl
                bool perRequestSplit = !hello.IsClientHello && _cfg.SplitHttpHost;
                Relay.Bridge(client, upstream, _counters, perRequestSplit, Math.Min(_cfg.FragmentDelayMs, 2));
            }
            catch (Exception ex)
            {
                Log.Debug("Tünel hatası ({0}): {1}", listenPort, ex.Message);
            }
            finally
            {
                lock (_lock) { _clients.Remove(client); }
                try { if (upstream != null) upstream.Close(); } catch { }
                try { client.Close(); } catch { }
            }
        }
    }
}
