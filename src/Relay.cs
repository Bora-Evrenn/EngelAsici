using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Proxy (ProxyServer) ve şeffaf tünel (TransparentTunnel) için ORTAK aktarım katmanı.
    /// Eskiden iki sınıfta ayrı ayrı yazılmış ve zamanla birbirinden ayrışmış kodun tek hâli:
    /// soket ayarı, ilk paketi okuma, parçalı gönderim ve çift yönlü köprü.
    /// </summary>
    internal static class Relay
    {
        /// <summary>Köprü tamponu (her yön için).</summary>
        private const int BufferSize = 64 * 1024;

        // TCP keepalive: 30 sn sessizlikten sonra 5 sn arayla yokla. Karşı taraf ölmüşse
        // (Wi-Fi değişimi, uyku, modem yeniden başlatma) bağlantı ve iş parçacıkları
        // sonsuza kadar asılı kalmaz. Normal boşta bekleyen bağlantıları KESMEZ.
        private const uint KeepAliveTimeMs = 30000;
        private const uint KeepAliveIntervalMs = 5000;

        /// <summary>Soketi aktarım için hazırlar: NoDelay, miras kapatma, keepalive.</summary>
        public static void Tune(TcpClient client)
        {
            if (client == null) return;
            try { client.NoDelay = true; } catch { }
            NetUtil.DisableInheritance(client.Client);
            try
            {
                byte[] values = new byte[12];
                BitConverter.GetBytes((uint)1).CopyTo(values, 0);
                BitConverter.GetBytes(KeepAliveTimeMs).CopyTo(values, 4);
                BitConverter.GetBytes(KeepAliveIntervalMs).CopyTo(values, 8);
                client.Client.IOControl(IOControlCode.KeepAliveValues, values, null);
            }
            catch
            {
                try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); }
                catch { }
            }
        }

        /// <summary>
        /// İstemcinin ilk veri paketini okur. TLS ise kaydın tamamını (en fazla
        /// <paramref name="recordWaitMs"/>) bekler; böylece SNI konumu doğru hesaplanır.
        /// Meşgul bekleme (Sleep döngüsü) yok: Socket.Poll ile olay bazlı bekler.
        /// </summary>
        public static byte[] ReadFirstPayload(TcpClient client, int firstReadTimeoutMs, int recordWaitMs)
        {
            Socket s = client.Client;
            byte[] buffer = new byte[16 * 1024 + 5];
            int n;

            try
            {
                if (!s.Poll(firstReadTimeoutMs * 1000, SelectMode.SelectRead)) return new byte[0];
                n = s.Receive(buffer, 0, buffer.Length, SocketFlags.None);
            }
            catch (SocketException) { return new byte[0]; }
            catch (ObjectDisposedException) { return new byte[0]; }
            if (n <= 0) return new byte[0];

            if (n >= 5 && buffer[0] == 0x16 && buffer[1] == 0x03)
            {
                int total = 5 + ((buffer[3] << 8) | buffer[4]);
                if (total > buffer.Length) total = buffer.Length;

                DateTime deadline = DateTime.UtcNow.AddMilliseconds(recordWaitMs);
                while (n < total)
                {
                    int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining <= 0) break;
                    try
                    {
                        if (!s.Poll(remaining * 1000, SelectMode.SelectRead)) break;
                        int read = s.Receive(buffer, n, total - n, SocketFlags.None);
                        if (read <= 0) break;
                        n += read;
                    }
                    catch { break; }
                }
            }

            byte[] payload = new byte[n];
            Buffer.BlockCopy(buffer, 0, payload, 0, n);
            return payload;
        }

        /// <summary>Parçaları sırayla, aralarında gecikmeyle gönderir.</summary>
        public static void SendParts(NetworkStream to, IList<byte[]> parts, int delayMs)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                byte[] p = parts[i];
                if (p == null || p.Length == 0) continue;
                to.Write(p, 0, p.Length);
                to.Flush();
                if (i < parts.Count - 1 && delayMs > 0) Thread.Sleep(delayMs);
            }
        }

        /// <summary>
        /// İlk paket için parçalama planı: TLS ClientHello ise TlsFragmenter, değilse
        /// (şifresiz HTTP) "Host:" değerinin ortasından iki parça.
        /// </summary>
        public static SplitPlan Plan(AppConfig cfg, byte[] payload, ClientHelloInfo hello)
        {
            if (hello != null && hello.IsClientHello)
                return TlsFragmenter.BuildPlan(cfg.ToSplitMode(), cfg.SplitPosition, cfg.Fragments, payload, hello);

            SplitPlan plan = new SplitPlan();
            int cut = cfg.SplitHttpHost ? FindHostCut(payload, payload.Length) : -1;
            if (cut > 0 && cut < payload.Length - 1)
            {
                plan.Parts.Add(TlsFragmenter.Slice(payload, 0, cut));
                plan.Parts.Add(TlsFragmenter.Slice(payload, cut, payload.Length - cut));
                plan.CutOffset = cut;
                plan.Description = string.Format("HTTP Host ortası @ {0}/{1} bayt", cut, payload.Length);
            }
            else
            {
                plan.Parts.Add(payload);
                plan.Description = "tek parça";
            }
            return plan;
        }

        /// <summary>
        /// Satır başındaki "Host:" başlık değerinin ORTA konumunu döndürür (büyük/küçük harf
        /// duyarsız). Bulunamazsa ya da değer çok kısaysa -1.
        /// </summary>
        public static int FindHostCut(byte[] buf, int len)
        {
            int start, end;
            if (!FindHostValue(buf, len, out start, out end)) return -1;
            int valueLen = end - start;
            if (valueLen < 4) return -1;
            return start + valueLen / 2;
        }

        /// <summary>"Host:" başlığındaki ad (port olmadan). Yoksa null.</summary>
        public static string ExtractHost(byte[] buf, int len)
        {
            int start, end;
            if (!FindHostValue(buf, Math.Min(len, 8192), out start, out end)) return null;
            string value = Encoding.ASCII.GetString(buf, start, end - start).Trim();
            if (value.Length == 0) return null;

            if (value.StartsWith("["))                        // [::1]:8080
            {
                int close = value.IndexOf(']');
                return close > 1 ? value.Substring(1, close - 1) : null;
            }
            int colon = value.LastIndexOf(':');
            if (colon > 0 && value.IndexOf(':') == colon) value = value.Substring(0, colon);
            return value;
        }

        private static bool FindHostValue(byte[] buf, int len, out int start, out int end)
        {
            start = end = -1;
            if (buf == null) return false;
            for (int i = 0; i + 5 < len; i++)
            {
                if (i > 0 && buf[i - 1] != (byte)'\n') continue;          // yalnızca satır başı
                if ((buf[i] | 0x20) != 'h' || (buf[i + 1] | 0x20) != 'o' ||
                    (buf[i + 2] | 0x20) != 's' || (buf[i + 3] | 0x20) != 't' || buf[i + 4] != ':')
                    continue;

                int s = i + 5;
                while (s < len && (buf[s] == ' ' || buf[s] == '\t')) s++;
                int e = s;
                while (e < len && buf[e] != '\r' && buf[e] != '\n') e++;
                if (e <= s) return false;
                start = s; end = e;
                return true;
            }
            return false;
        }

        /// <summary>İlk paket HTTP isteği gibi mi görünüyor?</summary>
        public static bool LooksLikeHttp(byte[] data)
        {
            if (data == null || data.Length < 5) return false;
            string head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 8));
            return head.StartsWith("GET ", StringComparison.Ordinal)
                || head.StartsWith("POST ", StringComparison.Ordinal)
                || head.StartsWith("HEAD ", StringComparison.Ordinal)
                || head.StartsWith("PUT ", StringComparison.Ordinal)
                || head.StartsWith("PATCH ", StringComparison.Ordinal)
                || head.StartsWith("OPTIONS ", StringComparison.Ordinal)
                || head.StartsWith("DELETE ", StringComparison.Ordinal);
        }

        /// <summary>Köprü sayaçları ve HTTP istek bölme ayarları.</summary>
        public sealed class Counters
        {
            public long BytesUp;
            public long BytesDown;
            public int Fragmented;
        }

        /// <summary>
        /// İki taraf arasında çift yönlü aktarım. Yukarı yön yeni iş parçacığında, aşağı yön
        /// çağıran iş parçacığında çalışır (bağlantı başına 1 iş parçacığı tasarrufu).
        /// Zaman aşımı YOKTUR (boşta bekleyen WebSocket/Discord gateway/SSE bağlantıları
        /// kopmaz); ölü bağlantıları TCP keepalive temizler.
        /// <paramref name="splitHttpRequests"/>: şifresiz HTTP'de her isteğin Host başlığı bölünür.
        /// </summary>
        public static void Bridge(TcpClient client, TcpClient upstream, Counters counters,
                                  bool splitHttpRequests, int splitDelayMs)
        {
            NetworkStream cs, us;
            try
            {
                cs = client.GetStream();
                us = upstream.GetStream();
                // NOT: 0 geçersizdir (ArgumentOutOfRangeException); sonsuz = Timeout.Infinite.
                cs.ReadTimeout = Timeout.Infinite; cs.WriteTimeout = Timeout.Infinite;
                us.ReadTimeout = Timeout.Infinite; us.WriteTimeout = Timeout.Infinite;
            }
            catch { return; }

            Thread up = new Thread(delegate()
            {
                Pump(cs, us, client, upstream, true, counters, splitHttpRequests, splitDelayMs);
            });
            up.IsBackground = true;
            up.Name = "EngelAsici-Up";
            up.Start();

            Pump(us, cs, upstream, client, false, counters, false, 0);
            up.Join();
        }

        private static void Pump(NetworkStream from, NetworkStream to, TcpClient fromClient, TcpClient toClient,
                                 bool isUp, Counters counters, bool splitHttp, int splitDelayMs)
        {
            byte[] buffer = new byte[BufferSize];
            bool graceful = false;
            try
            {
                while (true)
                {
                    int n = from.Read(buffer, 0, buffer.Length);
                    if (n <= 0) { graceful = true; break; }

                    int cut = splitHttp ? FindHostCut(buffer, n) : -1;
                    if (cut > 0 && cut < n)
                    {
                        to.Write(buffer, 0, cut);
                        to.Flush();
                        if (splitDelayMs > 0) Thread.Sleep(splitDelayMs);
                        to.Write(buffer, cut, n - cut);
                        if (counters != null) Interlocked.Increment(ref counters.Fragmented);
                    }
                    else
                    {
                        to.Write(buffer, 0, n);
                    }

                    if (counters != null)
                    {
                        if (isUp) Interlocked.Add(ref counters.BytesUp, n);
                        else Interlocked.Add(ref counters.BytesDown, n);
                    }
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (graceful)
                {
                    // Yarım kapatma: karşıya "gönderecek verim bitti" de, diğer yön sürsün
                    try { toClient.Client.Shutdown(SocketShutdown.Send); } catch { }
                }
                else
                {
                    // Hata/RST: diğer yönü de beklemeden kapat (iş parçacığı asılı kalmasın)
                    try { toClient.Client.Close(0); } catch { }
                    try { fromClient.Client.Close(0); } catch { }
                }
            }
        }
    }
}
