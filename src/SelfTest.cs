using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using EngelAsici.Enums;

namespace EngelAsici
{
    /// <summary>
    /// Uygulamanın kendi kendini doğrulaması: TLS ayrıştırma, parçalama,
    /// HTTP CONNECT, SOCKS5, düz HTTP ve gerçek TLS el sıkışması testleri.
    /// </summary>
    public static class SelfTest
    {
        private static int _passed;
        private static int _failed;

        public static int RunAll()
        {
            _passed = 0;
            _failed = 0;

            foreach (string arg in Environment.GetCommandLineArgs())
                if (string.Equals(arg, "--verbose", StringComparison.OrdinalIgnoreCase)) Log.Verbose = true;

            Console.WriteLine("=== EngelAsici kendi kendini test ===");
            Console.WriteLine("Yönetici yetkisi: {0}", Admin.IsElevated ? "var" : "yok");
            Console.WriteLine();

            Run("1. ClientHello ayrıştırma (SNI)", TestParse);
            Run("2. TLS kayıt bölme bütünlüğü", TestRecordSplit);
            Run("3. HTTP CONNECT + TLS parçalama", TestConnectSplit);
            Run("4. SOCKS5 + TLS parçalama", TestSocksSplit);
            Run("5. Düz HTTP + Host parçalama", TestPlainHttp);
            Run("6. Sabit konum modu", TestFixedMode);
            Run("7. DoH çözümleme (internet)", TestDoh);
            Run("8. Gerçek TLS el sıkışması (internet)", TestRealTls);
            Run("9. Genel mod: DNS yönlendirme", TestDnsHijack);
            Run("10. Genel mod: şeffaf tünel (TLS)", TestTransparentTls);
            Run("11. Cloudflare/Discord uyumu (record modu)", TestDiscordRecordMode);
            Run("12. Soket mirası (orphan port) koruması", TestHandleInheritance);
            Run("13. DNS zehirlenmesine karşı DoH önceliği (internet)", TestDohPriority);
            Run("14. Speedtest (:8080) tüneli", TestSpeedPort8080);
            Run("15. Boşta bekleyen bağlantı kopmaz (12 sn, proxy)", TestIdleConnectionSurvives);
            Run("16. Seçici DNS yönlendirme + canlılık sondası", TestSelectiveHijack);
            Run("17. Var olmayan ad, diğer adları düşürmez; engel adresi kullanılmaz (internet)", TestNoPoisonFallback);
            Run("18. Bölünmüş ClientHello'yu reddeden sunucuda yöntem değişir", TestAdaptiveFallback);
            Run("19. Microsoft oturum açma, record modunda (internet)", TestMicrosoftLogin);
            Run("20. PAC: Microsoft doğrudan, diğerleri proxy; proxy ölürse DIRECT", TestPac);
            Run("21. NRPT kuralı yalnızca listedeki adları kapsar", TestNrptNames);

            Console.WriteLine();
            Console.WriteLine("=== Sonuç: {0} başarılı, {1} başarısız ===", _passed, _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Func<bool> test)
        {
            bool ok;
            try
            {
                ok = test();
            }
            catch (Exception ex)
            {
                Console.WriteLine("[HATA] {0}: {1}", name, ex.Message);
                _failed++;
                return;
            }

            if (ok)
            {
                _passed++;
                Console.WriteLine("[BASARILI] {0}", name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[BASARISIZ] {0}", name);
            }
        }

        private static void WriteU16(Stream s, int value)
        {
            s.WriteByte((byte)((value >> 8) & 0xFF));
            s.WriteByte((byte)(value & 0xFF));
        }

        /// <summary>Gerçekçi bir TLS 1.3 ClientHello üretir (tek kayıt).</summary>
        public static byte[] BuildClientHello(string host)
        {
            byte[] hostBytes = Encoding.ASCII.GetBytes(host);

            MemoryStream sniData = new MemoryStream();
            WriteU16(sniData, hostBytes.Length + 3);
            sniData.WriteByte(0);
            WriteU16(sniData, hostBytes.Length);
            sniData.Write(hostBytes, 0, hostBytes.Length);
            byte[] sniBytes = sniData.ToArray();

            MemoryStream ext = new MemoryStream();
            WriteU16(ext, 0x0000);
            WriteU16(ext, sniBytes.Length);
            ext.Write(sniBytes, 0, sniBytes.Length);

            byte[] sv = new byte[] { 0x02, 0x03, 0x04 };
            WriteU16(ext, 0x002b);
            WriteU16(ext, sv.Length);
            ext.Write(sv, 0, sv.Length);
            byte[] extBytes = ext.ToArray();

            MemoryStream body = new MemoryStream();
            body.Write(new byte[] { 0x03, 0x03 }, 0, 2);
            byte[] random = new byte[32];
            new Random(1337).NextBytes(random);
            body.Write(random, 0, 32);
            body.WriteByte(0);                                     // session_id uzunluğu

            byte[] ciphers = new byte[] { 0x13, 0x01, 0x13, 0x02, 0x13, 0x03, 0xC0, 0x2F };
            WriteU16(body, ciphers.Length);
            body.Write(ciphers, 0, ciphers.Length);

            body.WriteByte(1);
            body.WriteByte(0);                                     // compression: null
            WriteU16(body, extBytes.Length);
            body.Write(extBytes, 0, extBytes.Length);
            byte[] bodyBytes = body.ToArray();

            MemoryStream hs = new MemoryStream();
            hs.WriteByte(0x01);
            hs.WriteByte((byte)((bodyBytes.Length >> 16) & 0xFF));
            hs.WriteByte((byte)((bodyBytes.Length >> 8) & 0xFF));
            hs.WriteByte((byte)(bodyBytes.Length & 0xFF));
            hs.Write(bodyBytes, 0, bodyBytes.Length);
            byte[] hsBytes = hs.ToArray();

            MemoryStream rec = new MemoryStream();
            rec.WriteByte(0x16);
            rec.WriteByte(0x03);
            rec.WriteByte(0x01);
            WriteU16(rec, hsBytes.Length);
            rec.Write(hsBytes, 0, hsBytes.Length);
            return rec.ToArray();
        }

        private static byte[] ReadExactly(NetworkStream ns, int count)
        {
            byte[] buffer = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = ns.Read(buffer, off, count - off);
                if (n <= 0) throw new IOException("Beklenmedik bağlantı sonu.");
                off += n;
            }
            return buffer;
        }

        private static string ReadStatusLine(NetworkStream ns)
        {
            StringBuilder sb = new StringBuilder();
            while (sb.Length < 512)
            {
                int b = ns.ReadByte();
                if (b < 0) break;
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
            }
            return sb.ToString();
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static int FreePort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Testler için yerel hedef sunucu: yankı (echo) veya HTTP yanıtı.</summary>
        private sealed class TcpTarget : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly bool _http;
            private readonly List<int> _chunks = new List<int>();
            private readonly MemoryStream _received = new MemoryStream();
            private readonly object _gate = new object();

            public int Port { get; private set; }

            public TcpTarget(bool httpResponse)
            {
                _http = httpResponse;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                Thread t = new Thread(Loop);
                t.IsBackground = true;
                t.Start();
            }

            public List<int> ChunkSizes { get { lock (_gate) return new List<int>(_chunks); } }
            public byte[] Received { get { lock (_gate) return _received.ToArray(); } }

            private void Loop()
            {
                while (true)
                {
                    TcpClient client;
                    try { client = _listener.AcceptTcpClient(); }
                    catch { return; }

                    Thread t = new Thread(delegate() { Serve(client); });
                    t.IsBackground = true;
                    t.Start();
                }
            }

            private void Serve(TcpClient client)
            {
                try
                {
                    client.NoDelay = true;
                    NetworkStream ns = client.GetStream();
                    ns.ReadTimeout = 15000;
                    byte[] buffer = new byte[65536];
                    bool responded = false;

                    while (true)
                    {
                        int n;
                        try { n = ns.Read(buffer, 0, buffer.Length); }
                        catch (IOException) { break; }
                        if (n <= 0) break;

                        byte[] all;
                        lock (_gate)
                        {
                            _chunks.Add(n);
                            _received.Write(buffer, 0, n);
                            all = _received.ToArray();
                        }

                        if (_http)
                        {
                            if (!responded && IndexOfCrlfCrlf(all) >= 0)
                            {
                                byte[] resp = Encoding.ASCII.GetBytes(
                                    "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello");
                                ns.Write(resp, 0, resp.Length);
                                ns.Flush();
                                responded = true;
                            }
                        }
                        else
                        {
                            ns.Write(buffer, 0, n);
                            ns.Flush();
                        }
                    }
                }
                catch { }
                finally
                {
                    try { client.Close(); } catch { }
                }
            }

            public void Dispose()
            {
                try { _listener.Stop(); } catch { }
            }
        }

        private static int IndexOfCrlfCrlf(byte[] buffer)
        {
            for (int i = 0; i + 3 < buffer.Length; i++)
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return i;
            return -1;
        }

        /// <summary>Testlerde kullanılan proxy sarmalayıcı.</summary>
        private sealed class ProxyHandle : IDisposable
        {
            public readonly ProxyServer Server;

            public ProxyHandle(AppConfig cfg)
            {
                Server = new ProxyServer(cfg);
                Server.Start();
            }

            public int Port { get { return Server.Port; } }

            public void Dispose()
            {
                try { Server.Stop(); } catch { }
            }
        }

        private static AppConfig TestConfig()
        {
            AppConfig cfg = new AppConfig();
            cfg.Port = FreePort();
            cfg.Mode = "sni";
            cfg.Fragments = 2;
            cfg.FragmentDelayMs = 60;
            cfg.EnableHttpProxy = true;
            cfg.EnableSocks5 = true;
            cfg.Verbose = false;
            cfg.SplitHttpHost = true;
            return cfg;
        }

        // ------------------------------------------------------------ testler

        private static bool TestParse()
        {
            byte[] hello = BuildClientHello("www.wikipedia.org");
            ClientHelloInfo info = TlsFragmenter.Parse(hello, hello.Length);
            Console.WriteLine("    {0}", info);
            if (!info.IsClientHello) return false;
            if (info.Sni != "www.wikipedia.org") return false;
            if (info.SniOffset <= 0) return false;
            if (info.TotalLength != hello.Length) return false;

            SplitPlan plan = TlsFragmenter.BuildPlan(SplitMode.Sni, 3, 2, hello, info);
            Console.WriteLine("    plan: {0}", plan.Description);
            if (plan.Parts.Count != 2) return false;

            int cut = plan.Parts[0].Length;
            bool insideSni = cut > info.SniOffset && cut < info.SniOffset + info.SniLength;
            bool lengthOk = plan.Parts[0].Length + plan.Parts[1].Length == hello.Length;
            return insideSni && lengthOk;
        }

        private static bool TestRecordSplit()
        {
            byte[] hello = BuildClientHello("api.example.com");
            ClientHelloInfo info = TlsFragmenter.Parse(hello, hello.Length);
            SplitPlan plan = TlsFragmenter.BuildPlan(SplitMode.Record, 3, 2, hello, info);
            Console.WriteLine("    plan: {0}", plan.Description);

            if (plan.Parts.Count != 2) return false;

            byte[] p1 = plan.Parts[0];
            byte[] p2 = plan.Parts[1];
            if (p1[0] != 0x16 || p2[0] != 0x16) return false;

            int l1 = (p1[3] << 8) | p1[4];
            int l2 = (p2[3] << 8) | p2[4];
            if (l1 + 5 != p1.Length || l2 + 5 != p2.Length) return false;

            MemoryStream rejoined = new MemoryStream();
            rejoined.Write(p1, 5, l1);
            rejoined.Write(p2, 5, l2);
            byte[] joined = rejoined.ToArray();

            if (joined.Length != hello.Length - 5) return false;
            for (int i = 0; i < joined.Length; i++)
                if (joined[i] != hello[5 + i]) return false;

            return true;
        }

        private static bool TestFixedMode()
        {
            byte[] data = new byte[200];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)i;
            ClientHelloInfo none = new ClientHelloInfo();

            SplitPlan plan2 = TlsFragmenter.BuildPlan(SplitMode.Fixed, 5, 2, data, none);
            Console.WriteLine("    2 parça: {0}", plan2.Description);
            if (plan2.Parts.Count != 2) return false;
            if (plan2.Parts[0].Length != 5 || plan2.Parts[1].Length != 195) return false;

            SplitPlan plan4 = TlsFragmenter.BuildPlan(SplitMode.Fixed, 5, 4, data, none);
            Console.WriteLine("    4 parça: {0}", plan4.Description);
            if (plan4.Parts.Count != 4) return false;

            int total = 0;
            foreach (byte[] part in plan4.Parts) total += part.Length;
            return total == data.Length;
        }

        private static bool TestDoh()
        {
            IPAddress[] ips = Doh.Resolve("example.com");
            if (ips.Length == 0)
            {
                Console.WriteLine("    DoH yanıtı alınamadı (internet erişimi yok olabilir).");
                return false;
            }
            Console.WriteLine("    example.com -> {0}", ips[0]);
            return true;
        }

        private static bool TestConnectSplit()
        {
            using (TcpTarget target = new TcpTarget(false))
            using (ProxyHandle proxy = new ProxyHandle(TestConfig()))
            using (TcpClient client = new TcpClient())
            {
                client.NoDelay = true;
                client.Connect(IPAddress.Loopback, proxy.Port);
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 8000;

                string request = "CONNECT 127.0.0.1:" + target.Port + " HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(request);
                ns.Write(rb, 0, rb.Length);
                ns.Flush();

                string status = ReadStatusLine(ns);
                Console.WriteLine("    CONNECT yanıtı: {0}", status);
                if (status.IndexOf(" 200") < 0) return false;
                while (true)
                {
                    string line = ReadStatusLine(ns);
                    if (line.Length == 0) break;
                }

                byte[] hello = BuildClientHello("www.wikipedia.org");
                ns.Write(hello, 0, hello.Length);
                ns.Flush();

                byte[] echoed = ReadExactly(ns, hello.Length);
                bool intact = BytesEqual(echoed, hello);

                Thread.Sleep(250);
                List<int> chunks = target.ChunkSizes;
                Console.WriteLine("    hedefe ulaşan parça sayısı: {0} [{1}]",
                    chunks.Count, JoinInts(chunks));

                return intact && chunks.Count >= 2;
            }
        }

        private static bool TestSocksSplit()
        {
            using (TcpTarget target = new TcpTarget(false))
            using (ProxyHandle proxy = new ProxyHandle(TestConfig()))
            using (TcpClient client = new TcpClient())
            {
                client.NoDelay = true;
                client.Connect(IPAddress.Loopback, proxy.Port);
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 8000;

                ns.Write(new byte[] { 0x05, 0x01, 0x00 }, 0, 3);
                byte[] greet = ReadExactly(ns, 2);
                if (greet[0] != 0x05 || greet[1] != 0x00) return false;

                byte[] req = new byte[10];
                req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x01;
                req[4] = 127; req[5] = 0; req[6] = 0; req[7] = 1;
                req[8] = (byte)((target.Port >> 8) & 0xFF);
                req[9] = (byte)(target.Port & 0xFF);
                ns.Write(req, 0, req.Length);
                ns.Flush();

                byte[] reply = ReadExactly(ns, 10);
                Console.WriteLine("    SOCKS5 yanıt kodu: {0}", reply[1]);
                if (reply[1] != 0x00) return false;

                byte[] hello = BuildClientHello("cdn.example.net");
                ns.Write(hello, 0, hello.Length);
                ns.Flush();

                byte[] echoed = ReadExactly(ns, hello.Length);
                bool intact = BytesEqual(echoed, hello);

                Thread.Sleep(250);
                List<int> chunks = target.ChunkSizes;
                Console.WriteLine("    hedefe ulaşan parça sayısı: {0} [{1}]",
                    chunks.Count, JoinInts(chunks));

                return intact && chunks.Count >= 2;
            }
        }

        private static string JoinInts(List<int> values)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(values[i]);
            }
            return sb.ToString();
        }

        private static bool TestPlainHttp()
        {
            using (TcpTarget target = new TcpTarget(true))
            using (ProxyHandle proxy = new ProxyHandle(TestConfig()))
            using (TcpClient client = new TcpClient())
            {
                client.NoDelay = true;
                client.Connect(IPAddress.Loopback, proxy.Port);
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 8000;

                string hostPort = "127.0.0.1:" + target.Port;
                string request = "GET http://" + hostPort + "/test HTTP/1.1\r\n" +
                                 "Host: " + hostPort + "\r\nProxy-Connection: keep-alive\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(request);
                ns.Write(rb, 0, rb.Length);
                ns.Flush();

                byte[] buffer = new byte[4096];
                int n = ns.Read(buffer, 0, buffer.Length);
                if (n <= 0) return false;
                string response = Encoding.ASCII.GetString(buffer, 0, n);
                string firstLine = response.Split('\n')[0].Trim();
                Console.WriteLine("    yanıt: {0}", firstLine);

                Thread.Sleep(250);
                List<int> chunks = target.ChunkSizes;
                Console.WriteLine("    Host başlığı parçaları: {0} [{1}]", chunks.Count, JoinInts(chunks));

                bool serverSeesHost = response.IndexOf("hello", StringComparison.OrdinalIgnoreCase) >= 0;
                return firstLine.IndexOf("200") >= 0 && serverSeesHost && chunks.Count >= 2;
            }
        }

        private static bool TestRealTls()
        {
            AppConfig cfg = TestConfig();
            cfg.Mode = "sni";

            using (ProxyHandle proxy = new ProxyHandle(cfg))
            using (TcpClient client = new TcpClient())
            {
                client.NoDelay = true;
                try
                {
                    client.Connect(IPAddress.Loopback, proxy.Port);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("    Proxy'ye bağlanılamadı: {0}", ex.Message);
                    return false;
                }

                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = 20000;
                ns.WriteTimeout = 20000;

                string request = "CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(request);
                ns.Write(rb, 0, rb.Length);
                ns.Flush();

                string status = ReadStatusLine(ns);
                if (status.IndexOf(" 200") < 0)
                {
                    Console.WriteLine("    CONNECT yanıtı: {0}", status);
                    return false;
                }
                while (true)
                {
                    string line = ReadStatusLine(ns);
                    if (line.Length == 0) break;
                }

                using (SslStream ssl = new SslStream(ns, false, delegate { return true; }))
                {
                    ssl.AuthenticateAsClient("example.com");
                    Console.WriteLine("    TLS el sıkışması tamam: {0}", ssl.SslProtocol);

                    byte[] get = Encoding.ASCII.GetBytes(
                        "GET / HTTP/1.1\r\nHost: example.com\r\nConnection: close\r\n" +
                        "User-Agent: EngelAsici-Test\r\n\r\n");
                    ssl.Write(get, 0, get.Length);
                    ssl.Flush();

                    byte[] buf = new byte[512];
                    int n = ssl.Read(buf, 0, buf.Length);
                    if (n <= 0) return false;

                    string head = Encoding.ASCII.GetString(buf, 0, n);
                    Console.WriteLine("    yanıt: {0}", head.Split('\n')[0].Trim());
                    return head.StartsWith("HTTP/1.");
                }
            }
        }

        // ------------------------------------------------------------ genel mod testleri

        private static int FreeUdpPort()
        {
            using (UdpClient client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                return ((IPEndPoint)client.Client.LocalEndPoint).Port;
            }
        }

        private static byte[] QueryDns(int port, string name, int qtype)
        {
            return QueryDnsTo(IPAddress.Loopback, port, name, qtype);
        }

        private static byte[] QueryDnsTo(IPAddress server, int port, string name, int qtype)
        {
            byte[] query = DnsServer.BuildQuery(name, qtype);
            using (UdpClient client = new UdpClient())
            {
                client.Client.ReceiveTimeout = 4000;
                client.Send(query, query.Length, new IPEndPoint(server, port));
                IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                return client.Receive(ref remote);
            }
        }

        private static bool TestDnsHijack()
        {
            int port = FreeUdpPort();
            DnsServer dns = new DnsServer(port, true);
            try
            {
                dns.Start();
                if (!dns.SelfTest())
                {
                    Console.WriteLine("    DNS öz testi başarısız");
                    return false;
                }

                byte[] a = QueryDns(port, "example.com", 1);
                if (a == null || a.Length < 16)
                {
                    Console.WriteLine("    A yanıtı alınamadı");
                    return false;
                }
                int p = a.Length - 4;
                string ip = string.Format("{0}.{1}.{2}.{3}", a[p], a[p + 1], a[p + 2], a[p + 3]);
                Console.WriteLine("    example.com A -> {0}", ip);
                if (ip != DnsServer.HijackTarget) return false;

                byte[] aaaa = QueryDns(port, "example.com", 28);
                int ancount = aaaa == null ? -1 : ((aaaa[6] << 8) | aaaa[7]);
                Console.WriteLine("    example.com AAAA -> kayıt sayısı: {0}", ancount);
                if (ancount != 0) return false;

                // Özel loopback adresinde (127.0.0.3) de çalışıyor mu? (orphan port yedeği)
                DnsServer alt = new DnsServer(IPAddress.Parse("127.0.0.3"), IPAddress.Parse("127.0.0.3"), port + 1, true);
                try
                {
                    alt.Start();
                    byte[] custom = null;
                    try { custom = QueryDnsTo(IPAddress.Parse("127.0.0.3"), port + 1, "example.com", 1); }
                    catch (Exception ex) { Console.WriteLine("    özel bind sorgusu: {0}", ex.Message); }

                    if (custom == null || custom.Length < 16)
                    {
                        Console.WriteLine("    özel bind (127.0.0.3) yanıt vermedi");
                        return false;
                    }

                    int q = custom.Length - 4;
                    string customIp = string.Format("{0}.{1}.{2}.{3}",
                        custom[q], custom[q + 1], custom[q + 2], custom[q + 3]);
                    Console.WriteLine("    özel bind 127.0.0.3 -> {0}", customIp);
                    return customIp == "127.0.0.3";
                }
                finally
                {
                    alt.Stop();
                }
            }
            finally
            {
                dns.Stop();
            }
        }

        private static bool TestTransparentTls()
        {
            AppConfig cfg = TestConfig();
            int port = FreePort();

            TransparentTunnel tunnel = new TransparentTunnel(cfg);
            tunnel.UpstreamPortOverride = 443;      // test: dinlenen port yerine gerçek HTTPS portuna bağlan
            List<int> ports = new List<int>();
            ports.Add(port);
            tunnel.Start(ports);

            try
            {
                using (TcpClient client = new TcpClient())
                {
                    client.NoDelay = true;
                    client.Connect(IPAddress.Loopback, port);

                    using (SslStream ssl = new SslStream(client.GetStream(), false, delegate { return true; }))
                    {
                        ssl.AuthenticateAsClient("example.com");
                        Console.WriteLine("    tünel üzerinden TLS tamam: {0}", ssl.SslProtocol);

                        byte[] get = Encoding.ASCII.GetBytes(
                            "GET / HTTP/1.1\r\nHost: example.com\r\nConnection: close\r\n" +
                            "User-Agent: EngelAsici-Test\r\n\r\n");
                        ssl.Write(get, 0, get.Length);
                        ssl.Flush();

                        byte[] buffer = new byte[512];
                        int n = ssl.Read(buffer, 0, buffer.Length);
                        if (n <= 0) return false;

                        string head = Encoding.ASCII.GetString(buffer, 0, n);
                        Console.WriteLine("    yanıt: {0}", head.Split('\n')[0].Trim());
                        Console.WriteLine("    tünel: bağlantı {0}, parçalanan ClientHello {1}",
                            tunnel.TotalConnections, tunnel.FragmentedPayloads);

                        return head.StartsWith("HTTP/1.");
                    }
                }
            }
            finally
            {
                tunnel.Stop();
            }
        }

        /// <summary>
        /// Regresyon testi: Cloudflare ön yüzlü Discord, TCP seviyesinde bölmeyi reddedip
        /// iki TLS kaydına bölmeyi kabul ediyor. Discord/Chrome ile aynı TLS yığınını
        /// (BoringSSL) kullanan curl ile doğrulanır.
        /// </summary>
        /// <summary>
        /// Regresyon: köprü zaman aşımı "0" verilerek ayarlanıyordu (geçersiz, istisna) ve eski
        /// 8-20 sn'lik zaman aşımı kalıyordu → boşta bekleyen bağlantılar (Discord gateway,
        /// Claude yanıt akışı, WebSocket) kopuyordu. 12 sn sessizlikten sonra veri geçmeli.
        /// </summary>
        private static bool TestIdleConnectionSurvives()
        {
            TcpListener echo = new TcpListener(IPAddress.Loopback, 0);
            echo.Start();
            int echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
            Thread server = new Thread(delegate()
            {
                try
                {
                    using (TcpClient c = echo.AcceptTcpClient())
                    {
                        NetworkStream s = c.GetStream();
                        byte[] buf = new byte[1024];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) s.Write(buf, 0, n);
                    }
                }
                catch { }
            });
            server.IsBackground = true;
            server.Start();

            AppConfig cfg = TestConfig();
            ProxyServer proxy = new ProxyServer(cfg);
            proxy.Start();
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, proxy.Port);
                    NetworkStream ns = client.GetStream();
                    ns.ReadTimeout = 20000;

                    byte[] connect = Encoding.ASCII.GetBytes(
                        "CONNECT 127.0.0.1:" + echoPort + " HTTP/1.1\r\nHost: 127.0.0.1:" + echoPort + "\r\n\r\n");
                    ns.Write(connect, 0, connect.Length);
                    string reply = ReadLine(ns);
                    if (reply.IndexOf(" 200 ", StringComparison.Ordinal) < 0) return false;
                    while (ReadLine(ns).Length > 0) { }

                    if (!EchoRoundTrip(ns, "hello")) return false;

                    Console.WriteLine("    12 sn boşta bekleniyor...");
                    Thread.Sleep(12000);

                    bool ok = EchoRoundTrip(ns, "still-alive");
                    Console.WriteLine("    12 sn sonra veri: {0}", ok ? "geçti" : "BAĞLANTI KOPMUŞ");
                    return ok;
                }
            }
            finally
            {
                proxy.Stop();
                try { echo.Stop(); } catch { }
            }
        }

        private static string ReadLine(NetworkStream ns)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = ns.ReadByte();
                if (b < 0 || b == '\n') break;
                if (b != '\r') sb.Append((char)b);
            }
            return sb.ToString();
        }

        private static bool EchoRoundTrip(NetworkStream ns, string text)
        {
            try
            {
                byte[] data = Encoding.ASCII.GetBytes(text);
                ns.Write(data, 0, data.Length);
                byte[] back = new byte[data.Length];
                int got = 0;
                while (got < back.Length)
                {
                    int n = ns.Read(back, got, back.Length - got);
                    if (n <= 0) return false;
                    got += n;
                }
                return Encoding.ASCII.GetString(back) == text;
            }
            catch { return false; }
        }

        /// <summary>
        /// Seçici yönlendirme: listedeki ad (ve alt alan adı) 127.0.0.1'e, listede olmayan ad
        /// asla 127.0.0.1'e çözülmez (gerçek DNS'e iletilir). Canlılık sondası yerelde yanıtlanır.
        /// </summary>
        private static bool TestSelectiveHijack()
        {
            int port = FreePort();
            DnsServer dns = new DnsServer(port, true);
            dns.HijackAll = false;
            dns.SetHijackDomains(new string[] { "discord.com" });
            dns.Start();
            try
            {
                IPAddress sub = FirstA(QueryDns(port, "cdn.discord.com", 1));
                IPAddress exact = FirstA(QueryDns(port, "discord.com", 1));
                IPAddress probe = FirstA(QueryDns(port, DnsServer.ProbeName, 1));

                IPAddress other = null;
                bool otherAnswered = true;
                try { other = FirstA(QueryDns(port, "example.com", 1)); }
                catch { otherAnswered = false; }      // internet yoksa yanıt gelmeyebilir

                bool notLookalike = !dns.ShouldHijack("notdiscord.com");

                Console.WriteLine("    cdn.discord.com -> {0}, discord.com -> {1}", sub, exact);
                Console.WriteLine("    example.com -> {0}{1}", other == null ? "-" : other.ToString(),
                    otherAnswered ? "" : " (yanıt yok: internet?)");
                Console.WriteLine("    sonda -> {0}, notdiscord.com yönlendirilmez: {1}", probe, notLookalike);

                return IPAddress.Loopback.Equals(sub) && IPAddress.Loopback.Equals(exact) &&
                       IPAddress.Loopback.Equals(probe) && notLookalike &&
                       (other == null || !IPAddress.IsLoopback(other));
            }
            finally
            {
                dns.Stop();
            }
        }

        /// <summary>DNS yanıtındaki ilk A kaydı (yoksa null).</summary>
        private static IPAddress FirstA(byte[] r)
        {
            if (r == null || r.Length < 12) return null;
            int qd = (r[4] << 8) | r[5], an = (r[6] << 8) | r[7], off = 12;
            for (int i = 0; i < qd; i++) { off = SkipDnsName(r, off) + 4; }
            for (int i = 0; i < an && off + 10 <= r.Length; i++)
            {
                off = SkipDnsName(r, off);
                int type = (r[off] << 8) | r[off + 1];
                int rdlen = (r[off + 8] << 8) | r[off + 9];
                off += 10;
                if (type == 1 && rdlen == 4 && off + 4 <= r.Length)
                    return new IPAddress(new byte[] { r[off], r[off + 1], r[off + 2], r[off + 3] });
                off += rdlen;
            }
            return null;
        }

        private static int SkipDnsName(byte[] r, int off)
        {
            while (off < r.Length)
            {
                int len = r[off];
                if (len == 0) return off + 1;
                if ((len & 0xC0) == 0xC0) return off + 2;
                off += 1 + len;
            }
            return off;
        }

        private static bool TestDiscordRecordMode()
        {
            AppConfig cfg = TestConfig();
            cfg.Mode = "record";
            cfg.FragmentDelayMs = 15;

            int port = FreePort();
            TransparentTunnel tunnel = new TransparentTunnel(cfg);
            tunnel.UpstreamPortOverride = 443;

            List<int> ports = new List<int>();
            ports.Add(port);
            tunnel.Start(ports);

            try
            {
                string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
                if (!File.Exists(curl))
                {
                    Console.WriteLine("    curl.exe bulunamadı; test atlandı.");
                    return true;
                }

                string args = string.Format(
                    // --noproxy: ortamdaki HTTP(S)_PROXY değişkenleri testi tünelden saptırmasın
                    "-s -o NUL -m 15 -w \"%{{http_code}}\" --noproxy \"*\" --resolve discord.com:{0}:127.0.0.1 https://discord.com:{0}/",
                    port);

                string stdout, stderr;
                Proc.Run(curl, args, out stdout, out stderr, 25000);

                string code = (stdout ?? string.Empty).Trim();
                Console.WriteLine("    discord.com http={0}  (tünel: {1} bağlantı, {2} parçalanan)",
                    code, tunnel.TotalConnections, tunnel.FragmentedPayloads);

                if (code.Length == 0) code = "000";
                return code == "200" || code.StartsWith("2") || code.StartsWith("3");
            }
            finally
            {
                tunnel.Stop();
            }
        }

        /// <summary>
        /// Arayüz testi: hedefe curl ile bağlanır (Discord/Chrome ile aynı TLS yığını).
        /// proxyPort = 0 ise doğrudan (genel modda DNS yönlendirmesi üzerinden) bağlanır.
        /// </summary>
        public static string CheckWithCurl(string host, int proxyPort)
        {
            string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (!File.Exists(curl)) return CheckDirect(host);

            string args = "-s -o NUL -m 15 -w \"%{http_code}\"";
            // Açık proxy verilmediyse ortamdaki HTTP(S)_PROXY'yi yok say (yoksa genel mod yerine o ölçülür)
            if (proxyPort > 0) args += " --proxy http://127.0.0.1:" + proxyPort;
            else args += " --noproxy \"*\"";
            args += " https://" + host + "/";

            string stdout, stderr;
            Proc.Run(curl, args, out stdout, out stderr, 22000);

            string code = (stdout ?? string.Empty).Trim();
            if (code.Length == 0) code = "000";

            bool ok = code.StartsWith("2") || code.StartsWith("3");
            return (ok ? "BAŞARILI - " : "BAŞARISIZ - ") + host + " (HTTP " + code + ")";
        }

        /// <summary>Sade arayüz testi: alan adına doğrudan TLS bağlantısı (genel modda tünelden geçer).</summary>
        public static string CheckDirect(string host)
        {
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    client.NoDelay = true;
                    IAsyncResult ar = client.BeginConnect(host, 443, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(12000))
                        return "BAŞARISIZ - " + host + ": zaman aşımı";
                    client.EndConnect(ar);

                    using (SslStream ssl = new SslStream(client.GetStream(), false, delegate { return true; }))
                    {
                        ssl.ReadTimeout = 12000;
                        ssl.AuthenticateAsClient(host);

                        byte[] get = Encoding.ASCII.GetBytes(
                            "GET / HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n" +
                            "User-Agent: EngelAsici\r\n\r\n");
                        ssl.Write(get, 0, get.Length);
                        ssl.Flush();

                        byte[] buffer = new byte[512];
                        int n = ssl.Read(buffer, 0, buffer.Length);
                        if (n <= 0) return "BAŞARISIZ - " + host + ": yanıt yok";

                        string line = Encoding.ASCII.GetString(buffer, 0, n).Split('\n')[0].Trim();
                        return "BAŞARILI - " + host + " (" + ssl.SslProtocol + ") " + line;
                    }
                }
            }
            catch (Exception ex)
            {
                return "BAŞARISIZ - " + host + ": " + ex.Message;
            }
        }

        /// <summary>
        /// Alt süreçlerin dinleme soketini miras almadığını doğrular.
        /// (Miras alınırsa uygulama öldükten sonra port "orphan" kalır — kullanıcının yaşadığı sorun.)
        /// </summary>
        /// <summary>
        /// Standart dışı port (8080) tünellenebiliyor mu? Speedtest sunucuları bu portu kullanır;
        /// DNS ile 127.0.0.1'e yönlendirildikleri için tünel bu portu da dinlemelidir.
        /// </summary>
        private static bool TestSpeedPort8080()
        {
            IPAddress bind = IPAddress.Parse("127.0.0.4");
            AppConfig cfg = AppConfig.Load();
            cfg.Mode = "record";

            TransparentTunnel tunnel = new TransparentTunnel(cfg);
            tunnel.BindAddress = bind;
            List<int> ports = new List<int>();
            ports.Add(8080);

            try
            {
                tunnel.Start(ports);
                Thread.Sleep(400);

                using (TcpClient client = new TcpClient())
                {
                    client.ReceiveTimeout = 8000;
                    client.NoDelay = true;
                    client.Connect(bind, 8080);

                    NetworkStream ns = client.GetStream();
                    string request =
                        "GET /speedtest/latency.txt HTTP/1.0\r\n" +
                        "Host: sam1speedtest.turktelekom.com.tr:8080\r\n" +
                        "User-Agent: EngelAsici-selftest\r\n\r\n";
                    byte[] bytes = Encoding.ASCII.GetBytes(request);
                    ns.Write(bytes, 0, bytes.Length);
                    ns.Flush();

                    byte[] buffer = new byte[8192];
                    int n = ns.Read(buffer, 0, buffer.Length);
                    if (n <= 0) return false;

                    string response = Encoding.ASCII.GetString(buffer, 0, n);
                    Log.Info("    :8080 yanıtı: {0}", response.Split('\r')[0]);
                    return response.IndexOf("test=test", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("8080 tünel testi hatası: {0}", ex.Message);
                return false;
            }
            finally
            {
                try { tunnel.Stop(); } catch { }
            }
        }


        /// Windows DNS önbelleğindeki 195.175.254.x gibi cevaplar kullanılmamalı.
        /// </summary>
        private static bool TestNoPoisonFallback()
        {
            bool definitive;
            if (Doh.ParseAnswers("{\"Status\":3}", out definitive).Length != 0 || !definitive) return false;
            Doh.ParseAnswers("{\"Status\":2}", out definitive);
            if (definitive) return false;                       // SERVFAIL kesin yanıt değildir

            if (!DnsServer.HasBlockAddress(new IPAddress[] { IPAddress.Parse("195.175.254.2") })) return false;
            if (DnsServer.HasBlockAddress(new IPAddress[] { IPAddress.Parse("192.168.1.5") })) return false;

            NetUtil.ClearCache();
            Doh.ClearCache();
            for (int i = 0; i < 5; i++)
            {
                DnsServer.ResolveBest("yok-" + Guid.NewGuid().ToString("N") + ".com");
                IPAddress[] ips = DnsServer.ResolveBest("gateway.discord.gg");
                if (ips.Length == 0 || DnsServer.HasBlockAddress(ips)) return false;
                NetUtil.Forget("gateway.discord.gg");
            }
            return true;
        }

        /// <summary>Microsoft gibi davranan sunucu: ilk TLS kaydı tam ClientHello değilse susar.</summary>
        private static bool TestAdaptiveFallback()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int connections = 0;
            Thread server = new Thread(delegate()
            {
                while (true)
                {
                    TcpClient c;
                    try { c = listener.AcceptTcpClient(); } catch { return; }
                    Interlocked.Increment(ref connections);
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            NetworkStream s = c.GetStream();
                            byte[] rec = ReadExactly(s, 5);
                            byte[] body = ReadExactly(s, (rec[3] << 8) | rec[4]);
                            int hs = (body[1] << 16) | (body[2] << 8) | body[3];
                            if (body.Length < hs + 4) { Thread.Sleep(20000); return; }   // bölünmüş: yanıt yok
                            byte[] ok = Encoding.ASCII.GetBytes("TAMAM");
                            s.Write(ok, 0, ok.Length);
                            Thread.Sleep(500);
                        }
                        catch { }
                        finally { c.Close(); }
                    });
                }
            });
            server.IsBackground = true;
            server.Start();

            int oldTimeout = Adaptive.ReplyTimeoutMs;
            Adaptive.ReplyTimeoutMs = 700;
            Adaptive.Clear();
            AppConfig cfg = TestConfig();
            cfg.Mode = "record";
            try
            {
                using (ProxyHandle proxy = new ProxyHandle(cfg))
                {
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    byte[] hello = BuildClientHello("secici.example");
                    for (int round = 1; round <= 2; round++)
                    {
                        using (TcpClient client = new TcpClient())
                        {
                            client.Connect(IPAddress.Loopback, proxy.Port);
                            NetworkStream ns = client.GetStream();
                            ns.ReadTimeout = 6000;
                            byte[] rb = Encoding.ASCII.GetBytes("CONNECT 127.0.0.1:" + port + " HTTP/1.1\r\n\r\n");
                            ns.Write(rb, 0, rb.Length);
                            while (ReadStatusLine(ns).Length > 0) { }
                            ns.Write(hello, 0, hello.Length);
                            if (Encoding.ASCII.GetString(ReadExactly(ns, 5)) != "TAMAM") return false;
                        }
                        Console.WriteLine("    {0}. istek yanıtlandı; sunucuya toplam {1} bağlantı", round, connections);
                    }
                }
                return connections == 3;      // ilk istek 2 deneme, ikincisi öğrenilen yöntemle tek
            }
            finally
            {
                Adaptive.ReplyTimeoutMs = oldTimeout;
                Adaptive.Clear();
                listener.Stop();
            }
        }

        private static bool TestMicrosoftLogin()
        {
            AppConfig cfg = TestConfig();
            cfg.Mode = "record";
            bool all = true;
            using (ProxyHandle proxy = new ProxyHandle(cfg))
            {
                foreach (string host in new string[] { "login.live.com", "login.microsoftonline.com", "graph.microsoft.com" })
                {
                    string result = CheckWithCurl(host, proxy.Port);
                    Console.WriteLine("    {0}", result);
                    all &= result.StartsWith("BAŞARILI");
                }
            }
            return all;
        }

        private static bool TestPac()
        {
            AppConfig cfg = TestConfig();
            cfg.DirectDomains = new string[] { "*.ornek.com", "kotu\"];alert(1)//" };
            string script;
            using (ProxyHandle proxy = new ProxyHandle(cfg))
            using (WebClient web = new WebClient())
            {
                web.Proxy = null;
                script = web.DownloadString(Pac.Url(proxy.Port));
            }
            return script.Contains("\"live.com\"") && script.Contains("\"ornek.com\"") && !script.Contains("alert") &&
                   script.Contains("PROXY 127.0.0.1:" + cfg.Port + "; DIRECT") &&
                   Pac.OwnPort(Pac.Url(8899)) == 8899 && Pac.OwnPort("http://sirket.local/proxy.pac") == 0 &&
                   DirectDomains.Contains("login.live.com", null) && !DirectDomains.Contains("notlive.com", null);
        }

        private static bool TestNrptNames()
        {
            List<string> names = Nrpt.BuildNames(new string[] { "discord.com", "*.Roblox.com", "discord.com" }, false);
            return string.Join(",", names.ToArray()) == ".discord.com,discord.com,.roblox.com,roblox.com";
        }

        private static bool TestDohPriority()
        {
            NetUtil.ClearCache();
            bool oldPrefer = NetUtil.PreferDoh;
            NetUtil.PreferDoh = true;
            try
            {
                string source;
                IPAddress[] ips = NetUtil.Resolve("discord.com", out source);
                bool hasIp = ips != null && ips.Length > 0;
                bool viaDoh = string.Equals(source, "DoH", StringComparison.OrdinalIgnoreCase);
                bool poisoned = hasIp &&
                                (ips[0].ToString().StartsWith("195.175.254") || IPAddress.IsLoopback(ips[0]));

                Log.Info("    discord.com -> {0} ({1})",
                    hasIp ? ips[0].ToString() : "yok", source);
                return hasIp && viaDoh && !poisoned;
            }
            finally
            {
                NetUtil.PreferDoh = oldPrefer;
                NetUtil.ClearCache();
            }
        }


        private static bool TestHandleInheritance()
        {
            int controlPort = FreePort();      // miras AÇIK (kontrol)
            int guardedPort = FreePort();      // miras KAPALI (bizim çözümümüz)

            TcpListener control = new TcpListener(IPAddress.Loopback, controlPort);
            control.Start();

            TcpListener guarded = new TcpListener(IPAddress.Loopback, guardedPort);
            guarded.Start();
            NetUtil.DisableInheritance(guarded.Server);

            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 12 127.0.0.1 > NUL");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            Process child = Process.Start(psi);
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();

            bool guardedBusy;
            bool controlBusy;

            try
            {
                Thread.Sleep(800);
                control.Stop();
                guarded.Stop();
                Thread.Sleep(500);

                controlBusy = NetUtil.PortIsOpen("127.0.0.1", controlPort, 400);
                guardedBusy = NetUtil.PortIsOpen("127.0.0.1", guardedPort, 400);

                Console.WriteLine("    kontrol (miras açık): dolu={0} · korumalı: dolu={1}",
                    controlBusy, guardedBusy);
            }
            finally
            {
                try { child.Kill(); } catch { }
            }

            // Asıl ölçüt: bizim soketimiz çocuk sürece miras kalmamalı
            return guardedBusy == false;
        }

        /// <summary>GUI'deki "Bağlantı testi" düğmesi için: proxy üzerinden TLS el sıkışması dener.</summary>
        public static string CheckTunnel(int proxyPort, string host)
        {
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    client.NoDelay = true;
                    client.Connect(IPAddress.Loopback, proxyPort);
                    NetworkStream ns = client.GetStream();
                    ns.ReadTimeout = 15000;
                    ns.WriteTimeout = 15000;

                    string request = "CONNECT " + host + ":443 HTTP/1.1\r\nHost: " + host + ":443\r\n\r\n";
                    byte[] rb = Encoding.ASCII.GetBytes(request);
                    ns.Write(rb, 0, rb.Length);
                    ns.Flush();

                    string status = ReadStatusLine(ns);
                    if (status.IndexOf(" 200") < 0) return "BAŞARISIZ - proxy yanıtı: " + status;
                    while (true)
                    {
                        string line = ReadStatusLine(ns);
                        if (line.Length == 0) break;
                    }

                    using (SslStream ssl = new SslStream(ns, false, delegate { return true; }))
                    {
                        ssl.AuthenticateAsClient(host);

                        byte[] get = Encoding.ASCII.GetBytes(
                            "GET / HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n" +
                            "User-Agent: EngelAsici\r\n\r\n");
                        ssl.Write(get, 0, get.Length);
                        ssl.Flush();

                        byte[] buf = new byte[512];
                        int n = ssl.Read(buf, 0, buf.Length);
                        if (n <= 0) return "BAŞARISIZ - sunucudan yanıt gelmedi";

                        string head = Encoding.ASCII.GetString(buf, 0, n);
                        string firstLine = head.Split('\n')[0].Trim();
                        return "BAŞARILI - " + host + " (" + ssl.SslProtocol + ") " + firstLine;
                    }
                }
            }
            catch (Exception ex)
            {
                return "BAŞARISIZ - " + ex.Message;
            }
        }
    }
}

