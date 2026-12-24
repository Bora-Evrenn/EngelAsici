using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Yerel DPI-atlatma proxy'si: HTTP CONNECT + düz HTTP + SOCKS5 (aynı port, otomatik algılama).
    /// İstemcinin ilk TLS ClientHello paketi parçalanarak gönderilir; paket bazlı DPI
    /// filtreleri SNI/Host eşleştirmesi yapamaz. Aktarım <see cref="Relay"/> ile yapılır.
    /// </summary>
    public sealed class ProxyServer
    {
        private readonly AppConfig _cfg;
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        private readonly HashSet<TcpClient> _active = new HashSet<TcpClient>();
        private readonly object _activeLock = new object();

        private readonly Relay.Counters _counters = new Relay.Counters();
        private int _totalConnections;
        private int _failedConnects;

        public ProxyServer(AppConfig cfg)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            _cfg = cfg;
        }

        public bool Running { get { return _running; } }
        public int Port { get { return _cfg.Port; } }
        public int TotalConnections { get { return Thread.VolatileRead(ref _totalConnections); } }
        public int FragmentedPayloads { get { return Thread.VolatileRead(ref _counters.Fragmented); } }
        public int FailedConnects { get { return Thread.VolatileRead(ref _failedConnects); } }
        public long BytesUp { get { return Interlocked.Read(ref _counters.BytesUp); } }
        public long BytesDown { get { return Interlocked.Read(ref _counters.BytesDown); } }
        public int ActiveConnections { get { lock (_activeLock) { return _active.Count; } } }

        public string BindText
        {
            get { return string.Format("{0}:{1}", _cfg.BindAddress, _cfg.Port); }
        }

        public void Start()
        {
            if (_running) return;

            IPAddress bind;
            if (!IPAddress.TryParse(_cfg.BindAddress, out bind)) bind = IPAddress.Loopback;

            _listener = new TcpListener(bind, _cfg.Port);
            _listener.Start(512);
            NetUtil.DisableInheritance(_listener.Server);
            _running = true;

            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "EngelAsici-Accept";
            _acceptThread.Start();

            Log.Info("Dinleniyor: {0}  ({1})", BindText, _cfg.Describe());
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;

            try { if (_listener != null) _listener.Stop(); }
            catch { }

            TcpClient[] snapshot;
            lock (_activeLock)
            {
                snapshot = new TcpClient[_active.Count];
                _active.CopyTo(snapshot);
                _active.Clear();
            }
            foreach (TcpClient c in snapshot)
            {
                try { c.Close(); } catch { }
            }
            Log.Info("Proxy durduruldu. Toplam bağlantı: {0}, parçalanan ClientHello: {1}",
                TotalConnections, FragmentedPayloads);
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex)
                {
                    if (!_running) return;
                    Log.Debug("Accept hatası: {0}", ex.Message);
                    continue;
                }

                lock (_activeLock) { _active.Add(client); }

                try
                {
                    Thread t = new Thread(HandleClientThread);
                    t.IsBackground = true;
                    t.Name = "EngelAsici-Conn";
                    t.Start(client);
                }
                catch (Exception ex)
                {
                    // Kaynak tükenmesi: bağlantıyı düşür ama dinleyici ölmesin
                    Log.Debug("Bağlantı iş parçacığı açılamadı: {0}", ex.Message);
                    lock (_activeLock) { _active.Remove(client); }
                    try { client.Close(); } catch { }
                }
            }
        }

        private void HandleClientThread(object state)
        {
            TcpClient client = (TcpClient)state;
            Interlocked.Increment(ref _totalConnections);

            try
            {
                Relay.Tune(client);
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 20000;
                ns.WriteTimeout = 20000;

                int first = ns.ReadByte();
                if (first < 0) return;

                if (first == 0x05)
                {
                    if (!_cfg.EnableSocks5)
                    {
                        // SOCKS5 kapalı: "kabul edilebilir yöntem yok"
                        WriteAll(ns, new byte[] { 0x05, 0xFF });
                        return;
                    }
                    HandleSocks(client, ns);
                }
                else HandleHttp(client, ns, (byte)first);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Debug("Bağlantı hatası: {0}", ex.Message); }
            finally
            {
                lock (_activeLock) { _active.Remove(client); }
                try { client.Close(); } catch { }
            }
        }

        // ---------------------------------------------------------------- yardımcılar

        private static int ReadByteOrThrow(NetworkStream ns)
        {
            int b = ns.ReadByte();
            if (b < 0) throw new IOException("Bağlantı kapandı.");
            return b;
        }

        private static byte[] ReadExact(NetworkStream ns, int count)
        {
            byte[] buffer = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = ns.Read(buffer, off, count - off);
                if (n <= 0) throw new IOException("Bağlantı kapandı.");
                off += n;
            }
            return buffer;
        }

        private static void WriteAll(NetworkStream ns, byte[] data)
        {
            ns.Write(data, 0, data.Length);
            ns.Flush();
        }

        private static string SplitHostPort(string value, int defaultPort, out int port)
        {
            port = defaultPort;
            if (string.IsNullOrEmpty(value)) return value;
            string v = value.Trim();

            if (v.StartsWith("["))                       // [2606:4700::1111]:443
            {
                int close = v.IndexOf(']');
                if (close > 0)
                {
                    string host = v.Substring(1, close - 1);
                    if (close + 1 < v.Length && v[close + 1] == ':')
                    {
                        int p;
                        if (int.TryParse(v.Substring(close + 2), out p)) port = p;
                    }
                    return host;
                }
            }

            int idx = v.LastIndexOf(':');
            if (idx > 0 && v.IndexOf(':') == idx)        // tek iki nokta = host:port
            {
                int p;
                if (int.TryParse(v.Substring(idx + 1), out p))
                {
                    port = p;
                    return v.Substring(0, idx);
                }
            }
            return v;
        }

        private static bool ValidTarget(string host, int port)
        {
            return !string.IsNullOrEmpty(host) && port > 0 && port <= 65535;
        }

        /// <summary>İstek başlığını (CRLFCRLF dahil) okur; artakalan baytları <paramref name="extra"/> ile döndürür.</summary>
        private static byte[] ReadHeader(NetworkStream ns, byte firstByte, out byte[] extra)
        {
            extra = new byte[0];
            MemoryStream ms = new MemoryStream();
            ms.WriteByte(firstByte);
            byte[] buf = new byte[4096];
            int scanFrom = 0;

            while (true)
            {
                int len = (int)ms.Length;
                int end = IndexOfHeaderEnd(ms.GetBuffer(), scanFrom, len);
                if (end >= 0)
                {
                    byte[] all = ms.GetBuffer();
                    byte[] head = new byte[end];
                    Buffer.BlockCopy(all, 0, head, 0, end);
                    if (len > end)
                    {
                        extra = new byte[len - end];
                        Buffer.BlockCopy(all, end, extra, 0, extra.Length);
                    }
                    return head;
                }
                if (len > 65536) return null;
                scanFrom = Math.Max(0, len - 3);          // yalnızca yeni gelen kısmı tara

                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0) return null;
                ms.Write(buf, 0, n);
            }
        }

        private static int IndexOfHeaderEnd(byte[] buffer, int from, int length)
        {
            for (int i = from; i + 3 < length; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return i + 4;
            }
            return -1;
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 405: return "Method Not Allowed";
                case 502: return "Bad Gateway";
                case 504: return "Gateway Timeout";
                default: return "Error";
            }
        }

        private static void SendSimple(NetworkStream ns, int code, string message)
        {
            try
            {
                byte[] body = Encoding.UTF8.GetBytes(message + "\r\n");
                string header = string.Format(
                    "HTTP/1.1 {0} {1}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
                    "Content-Length: {2}\r\nConnection: close\r\nProxy-Agent: EngelAsici/1.0\r\n\r\n",
                    code, Reason(code), body.Length);
                byte[] hb = Encoding.ASCII.GetBytes(header);
                ns.Write(hb, 0, hb.Length);
                ns.Write(body, 0, body.Length);
                ns.Flush();
            }
            catch { }
        }

        /// <summary>Hedefe bağlanır; başarısızsa sayaç + günlük + null.</summary>
        private TcpClient ConnectUpstream(string kind, string host, int port)
        {
            try
            {
                TcpClient upstream = NetUtil.Connect(host, port);
                Relay.Tune(upstream);
                return upstream;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failedConnects);
                // Var olmayan alan adı (ör. disabled.invalid, telemetri uçları) bizim hatamız değil:
                // uyarı yerine ayrıntı kaydı → günlük gereksiz uyarılarla dolmasın
                SocketException se = ex as SocketException;
                if (se != null && se.SocketErrorCode == SocketError.HostNotFound)
                    Log.Debug("{0} {1}:{2} başarısız: {3}", kind, host, port, ex.Message);
                else
                    Log.Warn("{0} {1}:{2} başarısız: {3}", kind, host, port, ex.Message);
                return null;
            }
        }

        private void HandleHttp(TcpClient client, NetworkStream ns, byte firstByte)
        {
            byte[] extra;
            byte[] head = ReadHeader(ns, firstByte, out extra);
            if (head == null) return;

            string text = Encoding.ASCII.GetString(head);
            int lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
            string requestLine = lineEnd > 0 ? text.Substring(0, lineEnd) : text;
            string[] parts = requestLine.Split(' ');
            if (parts.Length < 3)
            {
                SendSimple(ns, 400, "Geçersiz istek satırı.");
                return;
            }

            if (!_cfg.EnableHttpProxy)
            {
                SendSimple(ns, 403, "HTTP proxy bu yapılandırmada kapalı.");
                return;
            }

            string method = parts[0].ToUpperInvariant();
            string target = parts[1];

            if (method == "GET" && target.Split('?')[0] == Pac.Path)
            {
                byte[] pac = Encoding.ASCII.GetBytes(Pac.Build(_cfg));
                WriteAll(ns, Combine(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\n" +
                    "Cache-Control: no-store\r\nContent-Length: " + pac.Length +
                    "\r\nConnection: close\r\n\r\n"), pac));
                return;
            }

            if (method == "CONNECT")
            {
                int port;
                string host = SplitHostPort(target, 443, out port);
                HandleConnect(client, ns, host, port, extra);
                return;
            }

            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                HandlePlainHttp(client, ns, head, extra, method, parts[parts.Length - 1], target);
                return;
            }

            SendSimple(ns, 400, "Bu proxy yalnızca CONNECT ve http:// mutlak adreslerini destekler.");
        }

        /// <summary>Şifresiz HTTP: isteği yeniden yazıp hedefe aktarır (Host başlığı her istekte bölünür).</summary>
        private void HandlePlainHttp(TcpClient client, NetworkStream ns, byte[] head, byte[] extra,
                                     string method, string version, string absoluteUri)
        {
            string rest = absoluteUri.Substring(7);
            int slash = rest.IndexOf('/');
            string authority = slash >= 0 ? rest.Substring(0, slash) : rest;
            string path = slash >= 0 ? rest.Substring(slash) : "/";

            int port;
            string host = SplitHostPort(authority, 80, out port);
            if (!ValidTarget(host, port))
            {
                SendSimple(ns, 400, "Geçersiz hedef.");
                return;
            }

            TcpClient upstream = ConnectUpstream("HTTP", host, port);
            if (upstream == null)
            {
                SendSimple(ns, 502, "Bağlantı kurulamadı: " + host);
                return;
            }

            try
            {
                string rebuilt = BuildRequestHeader(head, method + " " + path + " " + version, authority);
                byte[] first = Combine(Encoding.ASCII.GetBytes(rebuilt), extra);

                upstream = SendFirst(upstream, "HTTP", host, port, first);

                // Aynı bağlantıdaki sonraki istekler de proxy biçiminde (mutlak URI) gelir ve
                // doğrudan iletilir; Host başlığı her istekte bölünür.
                Relay.Bridge(client, upstream, _counters, _cfg.SplitHttpHost, SmallDelay());
            }
            finally
            {
                if (upstream != null) { try { upstream.Close(); } catch { } }
            }
        }

        private static string BuildRequestHeader(byte[] head, string newRequestLine, string hostForHostHeader)
        {
            string text = Encoding.ASCII.GetString(head);
            string[] lines = text.Split(new string[] { "\r\n" }, StringSplitOptions.None);

            StringBuilder sb = new StringBuilder(512);
            sb.Append(newRequestLine).Append("\r\n");

            bool hasHost = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) break;                        // başlık sonu
                if (line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) hasHost = true;
                sb.Append(line).Append("\r\n");
            }

            if (!hasHost) sb.Append("Host: ").Append(hostForHostHeader).Append("\r\n");
            sb.Append("\r\n");
            return sb.ToString();
        }

        /// <summary>HTTPS tünelleri (CONNECT) - DPI atlatmanın ana yolu.</summary>
        private void HandleConnect(TcpClient client, NetworkStream ns, string host, int port, byte[] pipelined)
        {
            if (!ValidTarget(host, port))
            {
                SendSimple(ns, 400, "Geçersiz CONNECT hedefi.");
                return;
            }

            TcpClient upstream = ConnectUpstream("CONNECT", host, port);
            if (upstream == null)
            {
                SendSimple(ns, 502, "Bağlantı kurulamadı: " + host);
                return;
            }

            try
            {
                WriteAll(ns, Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 Connection Established\r\nProxy-Agent: EngelAsici/1.0\r\n\r\n"));

                // İstemci ClientHello'yu CONNECT ile aynı pakette yollamış olabilir (eskiden atılıyordu)
                byte[] first = pipelined != null && pipelined.Length > 0
                    ? CompleteFirst(client, pipelined)
                    : Relay.ReadFirstPayload(client, 10000, 1500);

                if (first.Length > 0) upstream = SendFirst(upstream, "CONNECT", host, port, first);
                if (upstream == null) return;

                Relay.Bridge(client, upstream, _counters, false, 0);
            }
            finally
            {
                if (upstream != null) { try { upstream.Close(); } catch { } }
            }
        }

        /// <summary>SOCKS5 (RFC 1928) - CONNECT komutu, kimlik doğrulama yok.</summary>
        private void HandleSocks(TcpClient client, NetworkStream ns)
        {
            int methodCount = ReadByteOrThrow(ns);
            byte[] methods = ReadExact(ns, methodCount);
            if (Array.IndexOf(methods, (byte)0x00) < 0)
            {
                WriteAll(ns, new byte[] { 0x05, 0xFF });           // "kimlik doğrulamasız" desteklenmiyor
                return;
            }
            WriteAll(ns, new byte[] { 0x05, 0x00 });

            byte[] head = ReadExact(ns, 4);
            if (head[0] != 0x05) return;

            int cmd = head[1];
            int atyp = head[3];

            string host;
            switch (atyp)
            {
                case 0x01: host = new IPAddress(ReadExact(ns, 4)).ToString(); break;
                case 0x04: host = new IPAddress(ReadExact(ns, 16)).ToString(); break;
                case 0x03: host = Encoding.ASCII.GetString(ReadExact(ns, ReadByteOrThrow(ns))); break;
                default:
                    SendSocksReply(ns, 0x08);   // adres tipi desteklenmiyor
                    return;
            }

            int port = (ReadByteOrThrow(ns) << 8) | ReadByteOrThrow(ns);

            if (cmd != 0x01)                    // yalnızca CONNECT desteklenir
            {
                SendSocksReply(ns, 0x07);
                return;
            }

            TcpClient upstream = ConnectUpstream("SOCKS5", host, port);
            if (upstream == null)
            {
                SendSocksReply(ns, 0x05);       // bağlantı reddedildi
                return;
            }

            try
            {
                SendSocksReply(ns, 0x00);

                byte[] first = Relay.ReadFirstPayload(client, 10000, 1500);
                if (first.Length > 0) upstream = SendFirst(upstream, "SOCKS5", host, port, first);
                if (upstream == null) return;

                // Düz HTTP (80 vb.) ise sonraki isteklerin Host başlığı da bölünsün
                bool http = Relay.LooksLikeHttp(first);
                Relay.Bridge(client, upstream, _counters, http && _cfg.SplitHttpHost, SmallDelay());
            }
            finally
            {
                if (upstream != null) { try { upstream.Close(); } catch { } }
            }
        }

        private static void SendSocksReply(NetworkStream ns, byte code)
        {
            try { WriteAll(ns, new byte[] { 0x05, code, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }); }
            catch { }
        }

        /// <summary>
        /// CONNECT ile birlikte gelen kısmi TLS kaydını tamamlar (SNI konumu doğru hesaplansın).
        /// </summary>
        private static byte[] CompleteFirst(TcpClient client, byte[] partial)
        {
            if (partial.Length >= 5 && partial[0] == 0x16 && partial[1] == 0x03)
            {
                int total = 5 + ((partial[3] << 8) | partial[4]);
                if (partial.Length < total)
                {
                    byte[] more = ReadAvailable(client, total - partial.Length, 1500);
                    return Combine(partial, more);
                }
            }
            return partial;
        }

        private static byte[] ReadAvailable(TcpClient client, int wanted, int waitMs)
        {
            byte[] buf = new byte[wanted];
            int n = 0;
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            Socket s = client.Client;
            while (n < wanted)
            {
                int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) break;
                try
                {
                    if (!s.Poll(remaining * 1000, SelectMode.SelectRead)) break;
                    int r = s.Receive(buf, n, wanted - n, SocketFlags.None);
                    if (r <= 0) break;
                    n += r;
                }
                catch { break; }
            }
            if (n == wanted) return buf;
            byte[] result = new byte[n];
            Buffer.BlockCopy(buf, 0, result, 0, n);
            return result;
        }

        private static byte[] Combine(byte[] a, byte[] b)
        {
            if (b == null || b.Length == 0) return a;
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        /// <summary>Sonraki HTTP isteklerinin bölünmesinde kısa gecikme (her istekte 25 ms beklemeyelim).</summary>
        private int SmallDelay()
        {
            return Math.Min(_cfg.FragmentDelayMs, 2);
        }

        /// <summary>İlk paketi siteye uygun yöntemle gönderir; bağlantı değişmiş olabilir.</summary>
        private TcpClient SendFirst(TcpClient upstream, string kind, string host, int port, byte[] payload)
        {
            return Adaptive.SendFirst(_cfg, host, payload, TlsFragmenter.Parse(payload, payload.Length),
                upstream, delegate { return ConnectUpstream(kind, host, port); }, _counters, kind + " " + host);
        }
    }
}
